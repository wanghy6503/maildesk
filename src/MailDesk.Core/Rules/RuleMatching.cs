using System.Text;
using System.Text.RegularExpressions;
using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Rules;

/// <summary>條件比對需要的郵件欄位。</summary>
public sealed record RuleMessage
{
    public string Subject { get; init; } = string.Empty;

    public IReadOnlyList<EmailAddress> From { get; init; } = [];

    public IReadOnlyList<EmailAddress> To { get; init; } = [];

    public IReadOnlyList<EmailAddress> Cc { get; init; } = [];

    public IReadOnlyList<EmailAddress> Bcc { get; init; } = [];

    public IReadOnlyList<EmailAddress> ReplyTo { get; init; } = [];

    /// <summary>內文的純文字；內文還沒下載時為 <see langword="null"/>（沒有內文部分的郵件是空字串）。</summary>
    public string? Body { get; init; }

    /// <summary>附件的檔名。</summary>
    public IReadOnlyList<string> AttachmentNames { get; init; } = [];

    public bool HasAttachments { get; init; }
}

/// <summary>一條規則在比對時失敗，要被停用。</summary>
/// <param name="Rule">規則。</param>
/// <param name="Reason">原因：正規表示式逾時或無法建立。</param>
public sealed record RuleFailure(RuleId Rule, RuleDisabledReason Reason);

/// <summary>一封郵件依序比對規則的結果。</summary>
/// <param name="Matched">符合的規則，依規則的順序；遇到設定「不再處理後續」的規則時停在它。<see cref="NeedsBody"/> 時是空的。</param>
/// <param name="NeedsBody">
/// 結果取決於還沒下載的內文：這封郵件要在內文到達（或等待期限過了）之後再比對一次，這次不執行任何動作。
/// </param>
/// <param name="Failures">這次比對中失敗的規則；它們被當成不符合，之後的郵件也不再比對它們。</param>
public sealed record RuleMatchResult(IReadOnlyList<RuleId> Matched, bool NeedsBody, IReadOnlyList<RuleFailure> Failures);

/// <summary>
/// 依順序比對一個帳號的規則。建立時編譯條件（值的正規化、正規表示式），之後可以比對任意多封郵件。
/// </summary>
/// <remarks>
/// <para>
/// 條件本身是純邏輯（<see cref="RuleConditions"/>）：只依郵件的欄位與內文純文字，不依郵件的位置或旗標，
/// 所以前面規則的動作不會改變後面規則的條件結果，比對可以在寫入之前完成。
/// </para>
/// <para>
/// 比對器記得失敗的規則：正規表示式逾時或無法建立的規則被當成不符合，之後比對的郵件也略過它，
/// 讓同一批郵件不會反覆逾時。不是執行緒安全的，一次只在一個執行緒上使用。
/// </para>
/// </remarks>
public sealed class RuleMatcher
{
    private readonly List<CompiledRule> _rules = [];
    private readonly HashSet<RuleId> _failed = [];
    private readonly List<RuleFailure> _compileFailures = [];

    /// <param name="rules">帳號的規則，依順序；停用的規則略過。</param>
    /// <param name="regexTimeout">正規表示式單次比對的上限；預設是 <see cref="RuleValidator.RegexTimeout"/>。</param>
    public RuleMatcher(IEnumerable<MailRule> rules, TimeSpan? regexTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(rules);
        TimeSpan timeout = regexTimeout ?? RuleValidator.RegexTimeout;
        foreach (MailRule rule in rules.Where(rule => rule.Enabled).OrderBy(rule => rule.Order))
        {
            try
            {
                _rules.Add(new CompiledRule(rule.Id, rule.Definition, timeout));
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
            {
                _failed.Add(rule.Id);
                _compileFailures.Add(new RuleFailure(rule.Id, RuleDisabledReason.RegexInvalid));
            }
        }
    }

    /// <summary>有啟用而且可以比對的規則。</summary>
    public bool HasRules => _rules.Count > 0;

    /// <summary>有任何啟用的規則用到內文。</summary>
    public bool UsesBody => _rules.Exists(rule => rule.UsesBody);

    /// <summary>建立時正規表示式無法建立的規則；它們從一開始就被略過。</summary>
    public IReadOnlyList<RuleFailure> CompileFailures => _compileFailures;

    /// <summary>
    /// 依順序比對一封郵件。
    /// </summary>
    /// <param name="message">郵件。</param>
    /// <param name="bodyDeadlinePassed">
    /// 內文的等待期限已過（或不能等待，例如模擬與重跑）：還沒下載的內文讓內文條件不符合，而不是等待。
    /// </param>
    public RuleMatchResult Evaluate(RuleMessage message, bool bodyDeadlinePassed)
    {
        ArgumentNullException.ThrowIfNull(message);
        var normalized = new NormalizedMessage(message);
        var matched = new List<RuleId>();
        var failures = new List<RuleFailure>();
        foreach (CompiledRule rule in _rules)
        {
            if (_failed.Contains(rule.Id))
            {
                continue;
            }

            Truth result;
            try
            {
                result = rule.Evaluate(normalized, bodyDeadlinePassed);
            }
            catch (RegexMatchTimeoutException)
            {
                _failed.Add(rule.Id);
                failures.Add(new RuleFailure(rule.Id, RuleDisabledReason.RegexTimeout));
                continue;
            }

            if (result == Truth.Unknown)
            {
                return new RuleMatchResult([], NeedsBody: true, failures);
            }

            if (result == Truth.True)
            {
                matched.Add(rule.Id);
                if (rule.StopProcessing)
                {
                    break;
                }
            }
        }

        return new RuleMatchResult(matched, NeedsBody: false, failures);
    }

    private sealed class CompiledRule
    {
        private readonly RuleMatchMode _mode;
        private readonly CompiledCondition[] _conditions;

        public CompiledRule(RuleId id, RuleDefinition definition, TimeSpan timeout)
        {
            Id = id;
            _mode = definition.MatchMode;
            StopProcessing = definition.StopProcessing;
            _conditions = [.. definition.Conditions.Select(condition => new CompiledCondition(condition, timeout))];
        }

        public RuleId Id { get; }

        public bool StopProcessing { get; }

        public bool UsesBody => _conditions.Any(condition => condition.Field == RuleField.Body);

        public Truth Evaluate(NormalizedMessage message, bool bodyDeadlinePassed)
        {
            bool unknown = false;
            foreach (CompiledCondition condition in _conditions)
            {
                Truth result = condition.Evaluate(message, bodyDeadlinePassed);
                if (_mode == RuleMatchMode.All && result == Truth.False)
                {
                    return Truth.False;
                }

                if (_mode == RuleMatchMode.Any && result == Truth.True)
                {
                    return Truth.True;
                }

                unknown |= result == Truth.Unknown;
            }

            return unknown ? Truth.Unknown : _mode == RuleMatchMode.All ? Truth.True : Truth.False;
        }
    }

    private sealed class CompiledCondition
    {
        private readonly RuleCondition _condition;
        private readonly string _value;
        private readonly Regex? _regex;

        public CompiledCondition(RuleCondition condition, TimeSpan timeout)
        {
            _condition = condition;
            _value = RuleConditions.Normalize(condition.Value);
            _regex = condition.Comparison == RuleComparison.MatchesRegex && condition.Field != RuleField.HasAttachment
                ? RuleValidator.CreateRegex(condition.Value, timeout)
                : null;
        }

        public RuleField Field => _condition.Field;

        public Truth Evaluate(NormalizedMessage message, bool bodyDeadlinePassed)
        {
            if (_condition.Field == RuleField.HasAttachment)
            {
                return message.Source.HasAttachments == (_condition.Value == RuleCondition.True) ? Truth.True : Truth.False;
            }

            if (_condition.Field == RuleField.Body && message.Source.Body is null)
            {
                return bodyDeadlinePassed ? Truth.False : Truth.Unknown;
            }

            return RuleConditions.Compare(message.Values(_condition.Field), _condition.Comparison, _value, _regex) ? Truth.True : Truth.False;
        }
    }

    private enum Truth
    {
        False,
        True,
        Unknown,
    }
}

/// <summary>條件的比較：欄位的值、正規化與比較方式。純函式。</summary>
public static class RuleConditions
{
    /// <summary>NFKC 正規化；比較本身不分大小寫，所以不轉換大小寫。</summary>
    public static string Normalize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.IsNormalized(NormalizationForm.FormKC) ? text : text.Normalize(NormalizationForm.FormKC);
    }

    /// <summary>
    /// 一個條件是否符合郵件。內文還沒下載時內文條件不符合（等待內文的判斷在 <see cref="RuleMatcher"/>）。
    /// </summary>
    /// <param name="condition">條件；必須通過 <see cref="RuleValidator"/> 的檢查。</param>
    /// <param name="message">郵件。</param>
    /// <param name="regexTimeout">正規表示式的上限；預設是 <see cref="RuleValidator.RegexTimeout"/>。</param>
    /// <exception cref="RegexMatchTimeoutException">正規表示式的比對逾時。</exception>
    public static bool Matches(RuleCondition condition, RuleMessage message, TimeSpan? regexTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(condition);
        ArgumentNullException.ThrowIfNull(message);
        if (condition.Field == RuleField.HasAttachment)
        {
            return message.HasAttachments == (condition.Value == RuleCondition.True);
        }

        if (condition.Field == RuleField.Body && message.Body is null)
        {
            return false;
        }

        Regex? regex = condition.Comparison == RuleComparison.MatchesRegex
            ? RuleValidator.CreateRegex(condition.Value, regexTimeout ?? RuleValidator.RegexTimeout)
            : null;
        return Compare(Values(condition.Field, message).Select(Normalize), condition.Comparison, Normalize(condition.Value), regex);
    }

    /// <summary>
    /// 欄位的原始值（尚未正規化）：位址欄位是每個位址非空白的名稱與位址；附件是每個非空白的檔名；
    /// 主旨與內文各是一個值（還沒下載的內文是空字串）。
    /// </summary>
    internal static IEnumerable<string> Values(RuleField field, RuleMessage message) => field switch
    {
        RuleField.From => Addresses(message.From),
        RuleField.Recipients => Addresses([.. message.To, .. message.Cc, .. message.Bcc]),
        RuleField.Cc => Addresses(message.Cc),
        RuleField.ReplyTo => Addresses(message.ReplyTo),
        RuleField.Subject => [message.Subject],
        RuleField.Body => [message.Body ?? string.Empty],
        RuleField.AttachmentName => message.AttachmentNames.Where(name => !string.IsNullOrWhiteSpace(name)),
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
    };

    /// <summary>以比較方式比較欄位的值（都已正規化）。</summary>
    internal static bool Compare(IEnumerable<string> values, RuleComparison comparison, string value, Regex? regex) => comparison switch
    {
        RuleComparison.Contains => values.Any(v => v.Contains(value, StringComparison.OrdinalIgnoreCase)),
        RuleComparison.DoesNotContain => values.All(v => !v.Contains(value, StringComparison.OrdinalIgnoreCase)),
        RuleComparison.BeginsWith => values.Any(v => v.StartsWith(value, StringComparison.OrdinalIgnoreCase)),
        RuleComparison.EndsWith => values.Any(v => v.EndsWith(value, StringComparison.OrdinalIgnoreCase)),
        RuleComparison.EqualTo => values.Any(v => v.Equals(value, StringComparison.OrdinalIgnoreCase)),
        RuleComparison.MatchesRegex => values.Any(v => regex!.IsMatch(v)),
        _ => throw new ArgumentOutOfRangeException(nameof(comparison), comparison, null),
    };

    private static IEnumerable<string> Addresses(IEnumerable<EmailAddress> addresses)
    {
        foreach (EmailAddress address in addresses)
        {
            if (!string.IsNullOrWhiteSpace(address.DisplayName))
            {
                yield return address.DisplayName;
            }

            if (!string.IsNullOrWhiteSpace(address.Address))
            {
                yield return address.Address;
            }
        }
    }
}

/// <summary>一封郵件正規化後的欄位值，第一次用到時才計算，同一次比對中共用。</summary>
internal sealed class NormalizedMessage(RuleMessage source)
{
    private readonly Dictionary<RuleField, string[]> _values = [];

    public RuleMessage Source { get; } = source;

    public IReadOnlyList<string> Values(RuleField field)
    {
        if (!_values.TryGetValue(field, out string[]? values))
        {
            values = [.. RuleConditions.Values(field, Source).Select(RuleConditions.Normalize)];
            _values[field] = values;
        }

        return values;
    }
}
