namespace MailDesk.Core.Mail;

/// <summary>
/// 郵件的參照取樣：用來把郵件歸入討論串的 Message-ID 值。查詢與登記使用同一份取樣，
/// 所以登記過的值之後一定查得到。
/// </summary>
public sealed class ReferenceSample
{
    /// <summary>取樣最多的值數。</summary>
    public const int MaxValues = 100;

    /// <summary>超過這個長度的值不列入：它不是合理的 Message-ID，也不適合當成索引鍵。</summary>
    public const int MaxValueLength = 998;

    /// <summary>從 References 尾端取的值數。</summary>
    private const int ReferenceTailCount = 97;

    private ReferenceSample(IReadOnlyList<string> values, IReadOnlyList<string> lookupOrder)
    {
        Values = values;
        LookupOrder = lookupOrder;
    }

    /// <summary>
    /// 取樣的值，依序為：自己的 Message-ID、In-Reply-To 的最後一個值、References 的第一個值、
    /// References 的最後 97 個值；每個值都已正規化，去掉空字串與過長的值後去重，最多 100 個。
    /// </summary>
    public IReadOnlyList<string> Values { get; }

    /// <summary>
    /// 尋找既有討論串的順序：In-Reply-To、References 由後往前、自己的 Message-ID；
    /// 只含取樣中的值，第一個找到的決定討論串。
    /// </summary>
    public IReadOnlyList<string> LookupOrder { get; }

    /// <param name="messageId">自己的 Message-ID。</param>
    /// <param name="inReplyTo">In-Reply-To 標頭的值，依標頭中的順序。</param>
    /// <param name="references">References 標頭的值，依標頭中的順序。</param>
    public static ReferenceSample Create(string? messageId, IReadOnlyList<string> inReplyTo, IReadOnlyList<string> references)
    {
        ArgumentNullException.ThrowIfNull(inReplyTo);
        ArgumentNullException.ThrowIfNull(references);

        string own = MessageIdentity.NormalizeMessageId(messageId);
        string reply = inReplyTo.Count > 0 ? MessageIdentity.NormalizeMessageId(inReplyTo[^1]) : string.Empty;
        int tailStart = Math.Max(0, references.Count - ReferenceTailCount);

        // References 中被取樣的位置：第一個與最後 97 個
        var referencePositions = new List<int>();
        if (references.Count > 0 && tailStart > 0)
        {
            referencePositions.Add(0);
        }

        for (int i = tailStart; i < references.Count; i++)
        {
            referencePositions.Add(i);
        }

        var values = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        Add(own);
        Add(reply);
        foreach (int position in referencePositions)
        {
            Add(MessageIdentity.NormalizeMessageId(references[position]));
        }

        var lookup = new List<string>();
        var looked = new HashSet<string>(StringComparer.Ordinal);
        Look(reply);
        for (int i = referencePositions.Count - 1; i >= 0; i--)
        {
            Look(MessageIdentity.NormalizeMessageId(references[referencePositions[i]]));
        }

        Look(own);

        return new ReferenceSample(values, lookup);

        void Add(string value)
        {
            if (values.Count < MaxValues && IsUsable(value) && seen.Add(value))
            {
                values.Add(value);
            }
        }

        void Look(string value)
        {
            if (seen.Contains(value) && looked.Add(value))
            {
                lookup.Add(value);
            }
        }
    }

    private static bool IsUsable(string value) => value.Length is > 0 and <= MaxValueLength;
}
