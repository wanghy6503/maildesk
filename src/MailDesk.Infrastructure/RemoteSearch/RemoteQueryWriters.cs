using System.Globalization;
using MailKit.Search;

namespace MailDesk.Infrastructure.RemoteSearch;

/// <summary>把遠端查詢寫成 MailKit 的 <see cref="SearchQuery"/>（IMAP 的 <c>UID SEARCH</c>）。</summary>
internal static class ImapRemoteQuery
{
    /// <summary>
    /// 對應：文字 <c>TEXT</c>、<c>FROM</c>、<c>OR TO … OR CC … BCC …</c>、<c>CC</c>、<c>SUBJECT</c>、<c>BODY</c>；
    /// <c>UNSEEN</c>、<c>SEEN</c>、<c>FLAGGED</c>、<c>UNFLAGGED</c>、<c>DRAFT</c>；<c>SINCE</c>、<c>BEFORE</c>；<c>LARGER</c>、<c>SMALLER</c>；
    /// <c>NOT</c>、AND（並列）與二元的 <c>OR</c>。
    /// </summary>
    /// <exception cref="ArgumentException">含有 IMAP 不支援的條件，或是「沒有」：化簡時就不該留下它們。</exception>
    public static SearchQuery Build(RemoteNode node) => node switch
    {
        RemoteConstant { Value: true } => SearchQuery.All,
        RemoteText text => text.Field switch
        {
            RemoteTextField.Text => SearchQuery.MessageContains(text.Value),
            RemoteTextField.From => SearchQuery.FromContains(text.Value),
            RemoteTextField.To => SearchQuery.Or(SearchQuery.ToContains(text.Value), SearchQuery.Or(SearchQuery.CcContains(text.Value), SearchQuery.BccContains(text.Value))),
            RemoteTextField.Cc => SearchQuery.CcContains(text.Value),
            RemoteTextField.Subject => SearchQuery.SubjectContains(text.Value),
            RemoteTextField.Body => SearchQuery.BodyContains(text.Value),
            _ => throw new ArgumentException("IMAP cannot search attachment file names.", nameof(node)),
        },
        RemoteFlagCondition flag => flag.Flag switch
        {
            RemoteFlag.Unread => SearchQuery.NotSeen,
            RemoteFlag.Read => SearchQuery.Seen,
            RemoteFlag.Starred => SearchQuery.Flagged,
            RemoteFlag.Unstarred => SearchQuery.NotFlagged,
            RemoteFlag.Draft => SearchQuery.Draft,
            _ => throw new ArgumentException("IMAP cannot search for attachments.", nameof(node)),
        },
        RemoteDate date => date.OnOrAfter
            ? SearchQuery.DeliveredAfter(date.Date.ToDateTime(TimeOnly.MinValue))
            : SearchQuery.DeliveredBefore(date.Date.ToDateTime(TimeOnly.MinValue)),
        RemoteSize size => size.Larger ? SearchQuery.LargerThan(size.Bytes) : SearchQuery.SmallerThan(size.Bytes),
        RemoteNot not => SearchQuery.Not(Build(not.Operand)),
        RemoteAnd and => and.Operands.Select(Build).Aggregate(SearchQuery.And),
        RemoteOr or => or.Operands.Select(Build).Aggregate(SearchQuery.Or),
        _ => throw new ArgumentException($"IMAP cannot express {node.GetType().Name}.", nameof(node)),
    };
}

/// <summary>把遠端查詢寫成 Gmail 的 <c>X-GM-RAW</c> 查詢文字。</summary>
/// <remarks>
/// AND 以空白連接，OR 一律以括號包住（Gmail 的 OR 優先於 AND，加上括號就不必依賴優先序），在 OR 或否定之下的 AND 也加括號；
/// 否定是前置的 <c>-</c>。
/// </remarks>
internal static class GmailRawQuery
{
    /// <exception cref="ArgumentException">含有 Gmail 不支援的條件，或是常數：化簡時就不該留下它們。</exception>
    public static string Build(RemoteNode node) => Write(node);

    /// <summary>
    /// 必要時加上雙引號：值含有字母、數字與 <c>@ . _ +</c> 以外的字元、以這些以外的字元開頭，或是 Gmail 的運算子
    /// （<c>OR</c>、<c>AND</c>、<c>AROUND</c>）時。Gmail 的引號中沒有跳脫字元，值中的雙引號換成空白——
    /// Gmail 以詞比對、標點本來就是分隔，所以比對的結果相同。
    /// </summary>
    /// <param name="value">值。</param>
    /// <param name="always">一律加上引號（標籤名稱）。</param>
    public static string Quote(string value, bool always = false)
    {
        ArgumentNullException.ThrowIfNull(value);
        bool bare = !always
            && value.Length > 0
            && value.All(c => char.IsLetterOrDigit(c) || c is '@' or '.' or '_' or '+')
            && char.IsLetterOrDigit(value[0])
            && value is not ("OR" or "AND" or "AROUND");
        return bare ? value : "\"" + value.Replace('"', ' ') + "\"";
    }

    private static string Write(RemoteNode node) => node switch
    {
        RemoteText text => text.Field switch
        {
            RemoteTextField.Text or RemoteTextField.Body => Quote(text.Value),
            RemoteTextField.From => "from:" + Quote(text.Value),
            RemoteTextField.To => "to:" + Quote(text.Value),
            RemoteTextField.Cc => "cc:" + Quote(text.Value),
            RemoteTextField.Subject => "subject:" + Quote(text.Value),
            _ => "filename:" + Quote(text.Value),
        },
        RemoteFlagCondition flag => flag.Flag switch
        {
            RemoteFlag.Unread => "is:unread",
            RemoteFlag.Read => "is:read",
            RemoteFlag.Starred => "is:starred",
            RemoteFlag.Unstarred => "-is:starred",
            RemoteFlag.Draft => "in:drafts",
            _ => "has:attachment",
        },
        RemoteInstant instant => (instant.After ? "after:" : "before:") + instant.UnixSeconds.ToString(CultureInfo.InvariantCulture),
        RemoteSize size => (size.Larger ? "larger:" : "smaller:") + size.Bytes.ToString(CultureInfo.InvariantCulture),
        RemoteGmailLocation location => location.Operator,
        RemoteNot { Operand: RemoteFlagCondition { Flag: RemoteFlag.Unstarred } } => "is:starred",
        RemoteNot not => "-" + Grouped(not.Operand),
        RemoteAnd and => string.Join(' ', and.Operands.Select(Write)),
        RemoteOr or => "(" + string.Join(" OR ", or.Operands.Select(Grouped)) + ")",
        _ => throw new ArgumentException($"Gmail search cannot express {node.GetType().Name}.", nameof(node)),
    };

    /// <summary>作為否定或 OR 的運算元：AND 與本身以 <c>-</c> 開頭的寫法加上括號。</summary>
    private static string Grouped(RemoteNode node)
    {
        string written = Write(node);
        return node is RemoteAnd || written.StartsWith('-') ? "(" + written + ")" : written;
    }
}
