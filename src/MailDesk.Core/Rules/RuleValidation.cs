using System.Text.RegularExpressions;

namespace MailDesk.Core.Rules;

/// <summary>規則內容的問題。</summary>
public enum RuleValidationError
{
    /// <summary>名稱是空白。</summary>
    NameEmpty,

    /// <summary>沒有任何條件。</summary>
    NoConditions,

    /// <summary>沒有任何動作。</summary>
    NoActions,

    /// <summary>條件的值是空字串。</summary>
    ValueEmpty,

    /// <summary>「有附件」的比較方式不是等於，或值不是 <c>true</c>、<c>false</c>。</summary>
    HasAttachmentValueInvalid,

    /// <summary>正規表示式的語法錯誤，或使用了不回溯的引擎不支援的構造（例如反向參照、環視）。</summary>
    RegexInvalid,

    /// <summary>搬移到資料夾或加上標籤沒有指定目的地。</summary>
    DestinationRequired,

    /// <summary>其他動作指定了目的地。</summary>
    DestinationNotAllowed,

    /// <summary>目的資料夾或標籤不存在、不屬於這個帳號，或不能作為目的地（寄件備份、草稿、檢視、種類不符）。</summary>
    DestinationMissing,

    /// <summary>帳號不支援這個動作：使用標籤的帳號不能搬移到資料夾，使用資料夾的帳號不能加上標籤。</summary>
    ActionNotSupported,
}

/// <summary>規則內容的一個問題，以及它所在的條件或動作。</summary>
/// <param name="Error">問題。</param>
/// <param name="Condition">問題所在的條件的位置（從 0 開始）；與條件無關時為 <see langword="null"/>。</param>
/// <param name="Action">問題所在的動作的位置（從 0 開始）；與動作無關時為 <see langword="null"/>。</param>
public sealed record RuleValidationProblem(RuleValidationError Error, int? Condition = null, int? Action = null);

/// <summary>規則的內容有問題，沒有寫入。</summary>
public sealed class RuleValidationException : Exception
{
    public RuleValidationException()
        : this([])
    {
    }

    public RuleValidationException(string message)
        : base(message)
    {
        Problems = [];
    }

    public RuleValidationException(string message, Exception innerException)
        : base(message, innerException)
    {
        Problems = [];
    }

    /// <param name="problems">所有的問題，依條件、再依動作的順序。</param>
    public RuleValidationException(IReadOnlyList<RuleValidationProblem> problems)
        : base("The rule is not valid: " + string.Join(", ", (problems ?? []).Select(p => p.Error)))
    {
        ArgumentNullException.ThrowIfNull(problems);
        Problems = problems;
    }

    public IReadOnlyList<RuleValidationProblem> Problems { get; }
}

/// <summary>規則內容的檢查：不依帳號就能判斷的部分。純函式。</summary>
/// <remarks>
/// 目的地是否存在、帳號是否支援動作要讀帳號的資料夾，由儲存在寫入時檢查（<see cref="RuleValidationError.DestinationMissing"/>、
/// <see cref="RuleValidationError.ActionNotSupported"/>）。
/// </remarks>
public static class RuleValidator
{
    /// <summary>正規表示式在儲存與執行時共用的選項：不分大小寫、與文化無關、不回溯的引擎。</summary>
    public const RegexOptions RegexOptionsUsed = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;

    /// <summary>正規表示式單次比對的上限。</summary>
    public static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(100);

    /// <summary>檢查規則的內容；沒有問題時傳回空的清單。</summary>
    public static IReadOnlyList<RuleValidationProblem> Validate(RuleDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var problems = new List<RuleValidationProblem>();
        if (string.IsNullOrWhiteSpace(definition.Name))
        {
            problems.Add(new RuleValidationProblem(RuleValidationError.NameEmpty));
        }

        IReadOnlyList<RuleCondition> conditions = definition.Conditions ?? [];
        if (conditions.Count == 0)
        {
            problems.Add(new RuleValidationProblem(RuleValidationError.NoConditions));
        }

        for (int index = 0; index < conditions.Count; index++)
        {
            if (Check(conditions[index]) is RuleValidationError error)
            {
                problems.Add(new RuleValidationProblem(error, Condition: index));
            }
        }

        IReadOnlyList<RuleAction> actions = definition.Actions ?? [];
        if (actions.Count == 0)
        {
            problems.Add(new RuleValidationProblem(RuleValidationError.NoActions));
        }

        for (int index = 0; index < actions.Count; index++)
        {
            RuleAction action = actions[index];
            bool needsDestination = action.Kind is RuleActionKind.MoveToFolder or RuleActionKind.AddLabel;
            if (needsDestination && action.Folder is null)
            {
                problems.Add(new RuleValidationProblem(RuleValidationError.DestinationRequired, Action: index));
            }
            else if (!needsDestination && action.Folder is not null)
            {
                problems.Add(new RuleValidationProblem(RuleValidationError.DestinationNotAllowed, Action: index));
            }
        }

        return problems;
    }

    /// <summary>檢查規則的內容，有問題時擲出 <see cref="RuleValidationException"/>。</summary>
    public static void ThrowIfInvalid(RuleDefinition definition)
    {
        IReadOnlyList<RuleValidationProblem> problems = Validate(definition);
        if (problems.Count > 0)
        {
            throw new RuleValidationException(problems);
        }
    }

    /// <summary>以執行時相同的選項與上限建立正規表示式。</summary>
    /// <exception cref="ArgumentException">語法錯誤。</exception>
    /// <exception cref="NotSupportedException">不回溯的引擎不支援樣式中的構造。</exception>
    public static Regex CreateRegex(string pattern, TimeSpan timeout) => new(pattern, RegexOptionsUsed, timeout);

    private static RuleValidationError? Check(RuleCondition condition)
    {
        if (condition is null || string.IsNullOrEmpty(condition.Value))
        {
            return RuleValidationError.ValueEmpty;
        }

        if (condition.Field == RuleField.HasAttachment)
        {
            return condition.Comparison == RuleComparison.EqualTo && condition.Value is RuleCondition.True or RuleCondition.False
                ? null
                : RuleValidationError.HasAttachmentValueInvalid;
        }

        if (condition.Comparison == RuleComparison.MatchesRegex)
        {
            try
            {
                CreateRegex(condition.Value, RegexTimeout);
            }
            catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
            {
                return RuleValidationError.RegexInvalid;
            }
        }

        return null;
    }
}
