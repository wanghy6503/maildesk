namespace MailDesk.Core.Compose;

/// <summary>回覆與轉寄的 In-Reply-To 與 References。</summary>
/// <param name="InReplyTo">In-Reply-To（含角括號）；來源沒有 Message-ID 時為 <see langword="null"/>。</param>
/// <param name="References">References 的識別，依標頭的順序。</param>
public sealed record DraftReferences(string? InReplyTo, IReadOnlyList<string> References)
{
    /// <summary>References 最多保留的識別數；超過時保留第一個（討論串的起點）與最後幾個。</summary>
    public const int MaxReferences = 50;

    /// <summary>沒有 In-Reply-To 與 References（新信與再次寄送）。</summary>
    public static DraftReferences None { get; } = new(null, []);

    /// <summary>
    /// 依來源推導：References 是來源的 References 加上來源的 Message-ID，In-Reply-To 是來源的 Message-ID；
    /// 來源沒有 Message-ID 時沒有 In-Reply-To，References 就是來源的 References。
    /// 超過 <see cref="MaxReferences"/> 個時保留第一個與最後 <c>MaxReferences - 1</c> 個。
    /// </summary>
    public static DraftReferences FromSource(SourceMessage source)
    {
        ArgumentNullException.ThrowIfNull(source);
        string? messageId = string.IsNullOrWhiteSpace(source.MessageIdHeader) ? null : source.MessageIdHeader.Trim();
        List<string> chain = [.. source.References];
        if (messageId is not null)
        {
            chain.Add(messageId);
        }

        if (chain.Count > MaxReferences)
        {
            chain = [chain[0], .. chain.Skip(chain.Count - (MaxReferences - 1))];
        }

        return new DraftReferences(messageId, chain);
    }
}
