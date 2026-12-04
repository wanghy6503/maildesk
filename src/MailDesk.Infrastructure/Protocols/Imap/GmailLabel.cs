namespace MailDesk.Infrastructure.Protocols.Imap;

/// <summary>X-GM-LABELS 中一個值的種類。</summary>
public enum GmailLabelKind
{
    /// <summary>系統標籤（收件匣、寄件備份、草稿、重要），以 <see cref="GmailLabel.SystemLabel"/> 找到對應的標籤。</summary>
    System,

    /// <summary>略過的值：星號由 <c>\Flagged</c> 旗標表達，垃圾桶與垃圾郵件由副本所在的資料夾表達。</summary>
    Skipped,

    /// <summary>使用者的標籤，<see cref="GmailLabel.Path"/> 是它的路徑（已解碼），對應路徑相同的標籤。</summary>
    Named,
}

/// <summary>X-GM-LABELS 中的一個值與它的解讀。</summary>
public sealed record GmailLabel
{
    private GmailLabel(string value, GmailLabelKind kind, GmailSystemLabel? systemLabel)
    {
        Value = value;
        Kind = kind;
        SystemLabel = systemLabel;
    }

    /// <summary>伺服器送來的值（已解碼）。</summary>
    public string Value { get; }

    public GmailLabelKind Kind { get; }

    /// <summary>系統標籤；只有 <see cref="GmailLabelKind.System"/> 有。</summary>
    public GmailSystemLabel? SystemLabel { get; }

    /// <summary>使用者標籤的路徑；只有 <see cref="GmailLabelKind.Named"/> 有。</summary>
    public string? Path => Kind == GmailLabelKind.Named ? Value : null;

    /// <summary>
    /// 解讀一個值：<c>\Inbox</c>、<c>\Sent</c>、<c>\Draft</c>、<c>\Important</c> 是系統標籤；<c>\Starred</c>、<c>\Trash</c>、
    /// <c>\Spam</c> 略過；其他值都是使用者標籤的路徑。系統值不分大小寫。
    /// </summary>
    public static GmailLabel Classify(string value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return value.ToUpperInvariant() switch
        {
            "\\INBOX" => new(value, GmailLabelKind.System, GmailSystemLabel.Inbox),
            "\\SENT" => new(value, GmailLabelKind.System, GmailSystemLabel.Sent),
            "\\DRAFT" => new(value, GmailLabelKind.System, GmailSystemLabel.Drafts),
            "\\IMPORTANT" => new(value, GmailLabelKind.System, GmailSystemLabel.Important),
            "\\STARRED" or "\\TRASH" or "\\SPAM" => new(value, GmailLabelKind.Skipped, null),
            _ => new(value, GmailLabelKind.Named, null),
        };
    }

    /// <summary>
    /// 加上或去掉一個標籤時，<c>X-GM-LABELS</c> 中代表它的值：收件匣標籤是 <c>\Inbox</c>，其他標籤是它的路徑（已解碼，
    /// 送出時由用戶端程式庫編碼）。這與 <see cref="Classify"/> 對收件匣的解讀一致，同步讀回來的會是同一個標籤。
    /// </summary>
    /// <param name="path">標籤集合的路徑。</param>
    /// <param name="inbox">標籤集合的角色是收件匣。</param>
    public static string StoreValue(string path, bool inbox)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return inbox ? "\\Inbox" : path;
    }
}
