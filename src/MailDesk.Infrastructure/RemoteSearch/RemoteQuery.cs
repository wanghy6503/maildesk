namespace MailDesk.Infrastructure.RemoteSearch;

/// <summary>
/// 遠端查詢的中間形式：語法樹經過超集合的化簡之後，只剩下目標伺服器支援的條件與「全部」「沒有」兩個常數，
/// 再由 IMAP 或 Gmail 的輸出器寫成命令。常數只出現在整棵樹就是常數的時候。
/// </summary>
internal abstract record RemoteNode
{
    /// <summary>不加限制：符合所有郵件。</summary>
    public static readonly RemoteNode All = new RemoteConstant(true);

    /// <summary>不符合任何郵件。</summary>
    public static readonly RemoteNode None = new RemoteConstant(false);

    public bool IsAll => this is RemoteConstant { Value: true };

    public bool IsNone => this is RemoteConstant { Value: false };

    /// <summary>以 AND 連接：有「沒有」時是「沒有」，「全部」略去，同一運算子攤平。</summary>
    public static RemoteNode And(IEnumerable<RemoteNode> operands)
    {
        var flat = new List<RemoteNode>();
        foreach (RemoteNode operand in operands)
        {
            if (operand.IsNone)
            {
                return None;
            }

            if (operand.IsAll)
            {
                continue;
            }

            flat.AddRange(operand is RemoteAnd nested ? nested.Operands : [operand]);
        }

        return flat.Count switch
        {
            0 => All,
            1 => flat[0],
            _ => new RemoteAnd(flat),
        };
    }

    /// <summary>以 OR 連接：有「全部」時是「全部」，「沒有」略去，同一運算子攤平。</summary>
    public static RemoteNode Or(IEnumerable<RemoteNode> operands)
    {
        var flat = new List<RemoteNode>();
        foreach (RemoteNode operand in operands)
        {
            if (operand.IsAll)
            {
                return All;
            }

            if (operand.IsNone)
            {
                continue;
            }

            flat.AddRange(operand is RemoteOr nested ? nested.Operands : [operand]);
        }

        return flat.Count switch
        {
            0 => None,
            1 => flat[0],
            _ => new RemoteOr(flat),
        };
    }

    /// <summary>否定：常數互換，雙重否定消去。</summary>
    public static RemoteNode Not(RemoteNode operand) => operand switch
    {
        RemoteConstant constant => constant.Value ? None : All,
        RemoteNot inner => inner.Operand,
        _ => new RemoteNot(operand),
    };

    /// <summary>
    /// 有沒有不在否定之下（或在偶數層否定之下）的文字或欄位條件：只有位置、狀態、時間、大小等條件的查詢不送出，
    /// 只有否定的文字也不送出（它不縮小範圍，只會帶回任意的郵件）。
    /// </summary>
    public static bool HasPositiveText(RemoteNode node, bool positive = true) => node switch
    {
        RemoteText => positive,
        RemoteNot not => HasPositiveText(not.Operand, !positive),
        RemoteAnd and => and.Operands.Any(operand => HasPositiveText(operand, positive)),
        RemoteOr or => or.Operands.Any(operand => HasPositiveText(operand, positive)),
        _ => false,
    };
}

/// <summary>「全部」或「沒有」。</summary>
internal sealed record RemoteConstant(bool Value) : RemoteNode;

/// <summary>文字比對的對象。</summary>
internal enum RemoteTextField
{
    /// <summary>沒有欄位的文字：IMAP 的 <c>TEXT</c>（標頭與內文），Gmail 的原文。</summary>
    Text,
    From,

    /// <summary>To、Cc、Bcc：IMAP 寫成三者的 OR，Gmail 的 <c>to:</c> 本來就包含 Cc 與 Bcc。</summary>
    To,
    Cc,
    Subject,

    /// <summary>內文：IMAP 的 <c>BODY</c>；Gmail 沒有只比對內文的運算子，寫成原文。</summary>
    Body,

    /// <summary>附件檔名：只有 Gmail 支援（<c>filename:</c>）。</summary>
    FileName,
}

/// <summary>文字或欄位條件。</summary>
internal sealed record RemoteText(RemoteTextField Field, string Value) : RemoteNode;

/// <summary>郵件狀態的條件。</summary>
internal enum RemoteFlag
{
    Unread,
    Read,
    Starred,
    Unstarred,
    Draft,

    /// <summary>有附件：只有 Gmail 支援（<c>has:attachment</c>）。</summary>
    HasAttachment,
}

internal sealed record RemoteFlagCondition(RemoteFlag Flag) : RemoteNode;

/// <summary>IMAP 的日期條件：<c>SINCE</c>（這一天或之後）或 <c>BEFORE</c>（這一天之前），以伺服器的時區解讀。</summary>
internal sealed record RemoteDate(bool OnOrAfter, DateOnly Date) : RemoteNode;

/// <summary>Gmail 的時間條件：<c>after:</c> 或 <c>before:</c> 以 Unix 秒數。</summary>
internal sealed record RemoteInstant(bool After, long UnixSeconds) : RemoteNode;

/// <summary>大小條件：大於（<c>LARGER</c>、<c>larger:</c>）或小於（<c>SMALLER</c>、<c>smaller:</c>）這個位元組數。</summary>
internal sealed record RemoteSize(bool Larger, long Bytes) : RemoteNode;

/// <summary>Gmail 的位置運算子，已經是查詢文字（例如 <c>in:inbox</c>、<c>label:"專案"</c>、<c>is:starred</c>）。</summary>
internal sealed record RemoteGmailLocation(string Operator) : RemoteNode;

internal sealed record RemoteNot(RemoteNode Operand) : RemoteNode;

internal sealed record RemoteAnd(IReadOnlyList<RemoteNode> Operands) : RemoteNode;

internal sealed record RemoteOr(IReadOnlyList<RemoteNode> Operands) : RemoteNode;
