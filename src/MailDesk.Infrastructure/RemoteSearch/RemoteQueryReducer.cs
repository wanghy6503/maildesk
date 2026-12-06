using MailDesk.Core.Search;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Search;

namespace MailDesk.Infrastructure.RemoteSearch;

/// <summary>
/// 把語法樹化簡成一個帳號、一個資料夾的遠端查詢，結果一定是本機查詢（在這個資料夾的郵件上）的超集合。
/// </summary>
/// <remarks>
/// <para>
/// 以「極性」遞迴：不在否定之下（或在偶數層否定之下）的子樹要化簡成超集合，奇數層否定之下的子樹要化簡成子集合，
/// 否定之後才會是超集合。所以伺服器不支援的詞項在前者是「全部」、在後者是「沒有」——結果等於把含有它的最小子樹以「全部」取代，
/// 在 AND、OR 與否定之下都一樣。對這個帳號、這個資料夾確定成立或確定不成立的詞項（例如 <c>account:</c>）直接是常數。
/// </para>
/// <para>
/// 時間的界線有誤差時往安全的一側放寬：IMAP 的 <c>SINCE</c>、<c>BEFORE</c> 以伺服器的時區解讀日期，兩個時區相差最多 26 小時，
/// 所以超集合的一側多兩天、子集合的一側少兩天。簡繁通用開啟時，超集合一側的文字值另外以正規化值比對（原文 OR 正規化值）。
/// 沒有任何可以搜尋的內容的文字詞項（例如只有標點）與本機查詢一樣略過：從所在的 AND、OR 與否定中去掉。
/// </para>
/// <para>
/// 沒有欄位的文字與 <c>body:</c> 在伺服器上比對的範圍比本機大（IMAP 的 <c>TEXT</c> 包含所有標頭，<c>BODY</c> 包含附件與部分的標頭；
/// Gmail 的原文也比對附件），所以在超集合的一側可以直接送出，在子集合的一側卻不是子集合：否定的文字與內文不送出（是「沒有」，
/// 否定之後就不加限制）。主旨、寄件者、收件者與附件檔名在兩邊比對的是同一個欄位，兩側都送出。
/// </para>
/// </remarks>
internal sealed class RemoteQueryReducer
{
    /// <summary>IMAP 的日期條件在安全的一側放寬的天數。</summary>
    internal const int ServerDateMarginDays = 2;

    /// <summary>IMAP 的大小是 32 位元的數字；比它大的值無法送出，當作不支援。</summary>
    private const long MaxSize = uint.MaxValue - 1L;

    private static readonly DateOnly EarliestDate = new(1970, 1, 1);
    private static readonly DateOnly LatestDate = new(9999, 12, 30);

    private readonly RemoteSearchDialect _dialect;
    private readonly RemoteSearchAccount _account;
    private readonly RemoteSearchFolder _folder;
    private readonly SearchLocationCatalog _locations;
    private readonly ISearchTextNormalizer _normalizer;
    private readonly DateOnly _today;
    private readonly TimeZoneInfo _zone;

    public RemoteQueryReducer(
        RemoteSearchAccount account,
        RemoteSearchFolder folder,
        SearchLocationCatalog locations,
        ISearchTextNormalizer normalizer,
        DateOnly today,
        TimeZoneInfo zone)
    {
        _dialect = account.UsesLabels ? RemoteSearchDialect.Gmail : RemoteSearchDialect.Imap;
        _account = account;
        _folder = folder;
        _locations = locations;
        _normalizer = normalizer;
        _today = today;
        _zone = zone;
    }

    /// <summary>化簡整棵樹（超集合）。整棵樹都被略過（只有沒有可搜尋內容的文字）時是「沒有」：本機查詢沒有結果。</summary>
    public RemoteNode Reduce(SearchNode query) => Reduce(query, positive: true) ?? RemoteNode.None;

    /// <summary>極性的「不知道」：超集合的一側是「全部」，子集合的一側是「沒有」。</summary>
    private static RemoteNode Unknown(bool positive) => positive ? RemoteNode.All : RemoteNode.None;

    private RemoteNode? Reduce(SearchNode node, bool positive) => node switch
    {
        SearchTerm term => Term(term, positive),
        SearchNot not => Reduce(not.Operand, !positive) is { } operand ? RemoteNode.Not(operand) : null,
        SearchAnd and => Combine(and.Operands, positive, RemoteNode.And),
        SearchOr or => Combine(or.Operands, positive, RemoteNode.Or),
        _ => throw new ArgumentOutOfRangeException(nameof(node), node.GetType(), null),
    };

    private RemoteNode? Combine(IReadOnlyList<SearchNode> operands, bool positive, Func<IEnumerable<RemoteNode>, RemoteNode> combine)
    {
        List<RemoteNode> reduced = [.. operands.Select(operand => Reduce(operand, positive)).OfType<RemoteNode>()];
        return reduced.Count == 0 ? null : combine(reduced);
    }

    private RemoteNode? Term(SearchTerm term, bool positive)
    {
        string value = term.Value;
        switch (term.Field)
        {
            case SearchField.Text:
                return Text(RemoteTextField.Text, term, positive);
            case SearchField.Subject:
                return Text(RemoteTextField.Subject, term, positive);
            case SearchField.Body:
                return Text(RemoteTextField.Body, term, positive);
            case SearchField.FileName:
                return _dialect == RemoteSearchDialect.Gmail ? Text(RemoteTextField.FileName, term, positive) : IsSkipped(term) ? null : Unknown(positive);
            case SearchField.From:
                return Text(RemoteTextField.From, term, positive);
            case SearchField.To:
                return Text(RemoteTextField.To, term, positive);
            case SearchField.Cc:
                return Text(RemoteTextField.Cc, term, positive);
            case SearchField.Location:
                return Location(value, positive);
            case SearchField.Is when value == "draft" && _dialect == RemoteSearchDialect.Gmail && _folder.Role != CollectionRole.All:
                // Gmail 的草稿寫成草稿標籤，標籤只在所有郵件中有意義
                return Unknown(positive);
            case SearchField.Is:
                return new RemoteFlagCondition(value switch
                {
                    "unread" => RemoteFlag.Unread,
                    "read" => RemoteFlag.Read,
                    "starred" => RemoteFlag.Starred,
                    "unstarred" => RemoteFlag.Unstarred,
                    "draft" => RemoteFlag.Draft,
                    _ => throw new InvalidOperationException("The query was not validated."),
                });
            case SearchField.Has:
                return _dialect == RemoteSearchDialect.Gmail ? new RemoteFlagCondition(RemoteFlag.HasAttachment) : Unknown(positive);
            case SearchField.After or SearchField.Before:
                return Time(term.Field == SearchField.After, Parse<SearchDate>(value, SearchValues.TryParseDate).Resolve(_today), positive);
            case SearchField.NewerThan or SearchField.OlderThan:
                return Time(term.Field == SearchField.NewerThan, Parse<SearchRelativeTime>(value, SearchValues.TryParseRelativeTime).Start(_today), positive);
            case SearchField.Larger or SearchField.Smaller:
                long bytes = Parse<long>(value, SearchValues.TryParseSize);
                return bytes > MaxSize ? Unknown(positive) : new RemoteSize(term.Field == SearchField.Larger, bytes);
            case SearchField.Account:
                string key = value.Trim();
                return _account.Address.Equals(key, StringComparison.OrdinalIgnoreCase) || _account.Name.Equals(key, StringComparison.OrdinalIgnoreCase)
                    ? RemoteNode.All
                    : RemoteNode.None;
            default:
                throw new ArgumentOutOfRangeException(nameof(term), term.Field, null);
        }
    }

    private delegate bool TryParser<T>(string value, out T result);

    private static T Parse<T>(string value, TryParser<T> parse) =>
        parse(value, out T result) ? result : throw new InvalidOperationException("The query was not validated.");

    /// <summary>值含 <c>@</c> 而且沒有空白：本機以位址的相等比較，不略過也不正規化。</summary>
    private static bool IsAddress(SearchTerm term) =>
        term.Field is SearchField.From or SearchField.To or SearchField.Cc
        && term.Value.Trim() is var trimmed
        && trimmed.Contains('@', StringComparison.Ordinal)
        && !trimmed.Any(char.IsWhiteSpace);

    /// <summary>本機查詢略過的文字詞項：沒有任何可以搜尋的內容（例如只有標點），而且不是完整位址。</summary>
    private static bool IsSkipped(SearchTerm term) => !IsAddress(term) && SearchRouting.Route(term.Value, term.IsPhrase).IsEmpty;

    /// <summary>
    /// 文字或欄位條件：沒有可以搜尋的內容時略過；超集合的一側在正規化值與原文不同時以「原文 OR 正規化值」比對，
    /// 子集合的一側只用原文（原文的條件是兩者的子集合），沒有欄位的文字與內文在子集合的一側是「沒有」。完整位址不正規化，與本機相同。
    /// </summary>
    private RemoteNode? Text(RemoteTextField field, SearchTerm term, bool positive)
    {
        if (IsSkipped(term))
        {
            return null;
        }

        if (!positive && field is RemoteTextField.Text or RemoteTextField.Body)
        {
            return RemoteNode.None;
        }

        string value = IsAddress(term) ? term.Value.Trim() : term.Value;
        var original = new RemoteText(field, value);
        if (!positive || IsAddress(term) || _normalizer.Normalize(value) is not { } normalized || normalized == value
            || SearchRouting.Route(normalized, term.IsPhrase).IsEmpty)
        {
            return original;
        }

        return RemoteNode.Or([original, new RemoteText(field, normalized)]);
    }

    /// <summary>
    /// 時間：<paramref name="onOrAfter"/> 是收信時間在 <paramref name="day"/> 的本機 0 時或之後，否則是之前。
    /// IMAP 以日期往安全的一側放寬兩天；Gmail 以 Unix 秒數，對「之後」是大於還是大於等於都成立的一側。
    /// </summary>
    private RemoteNode Time(bool onOrAfter, DateOnly day, bool positive)
    {
        if (_dialect == RemoteSearchDialect.Imap)
        {
            // 超集合：之後的界線提早、之前的界線延後；子集合相反
            int shift = (onOrAfter == positive ? -1 : 1) * ServerDateMarginDays;
            return new RemoteDate(onOrAfter, ShiftClamped(day, shift));
        }

        long bound = SearchValues.StartOfDay(day, _zone).ToUnixTimeSeconds();

        // after:N 不論是大於還是大於等於 N：超集合用 N - 1、子集合用 N；before:N 不論是小於還是小於等於：超集合用 N、子集合用 N - 1
        long seconds = onOrAfter ? (positive ? bound - 1 : bound) : (positive ? bound : bound - 1);
        return new RemoteInstant(onOrAfter, Math.Max(0, seconds));
    }

    private static DateOnly ShiftClamped(DateOnly day, int days)
    {
        long number = Math.Clamp((long)day.DayNumber + days, EarliestDate.DayNumber, LatestDate.DayNumber);
        return DateOnly.FromDayNumber((int)number);
    }

    /// <summary>
    /// 位置：值對到的集合中屬於這個帳號的那些。一個都沒有時，這個帳號的郵件一定不符合（「沒有」）。
    /// IMAP：搜尋的資料夾就是其中之一時一定符合；否則郵件可能另有副本在那裡，是「不知道」——
    /// 頂層 AND 中的 <c>in:</c> 由規劃決定搜尋哪些資料夾，在 OR 或否定之下就是「全部」。
    /// Gmail：標籤與星號寫成運算子（只在所有郵件中有意義），所有郵件、垃圾桶、垃圾郵件三個資料夾由搜尋的資料夾直接決定。
    /// </summary>
    private RemoteNode Location(string value, bool positive)
    {
        List<SearchLocation> mine = [.. _locations.Resolve(value).Where(location => location.Account == _account.Id)];
        if (mine.Count == 0)
        {
            return RemoteNode.None;
        }

        if (_dialect == RemoteSearchDialect.Imap)
        {
            return mine.Any(location => location.Kind == SearchLocationKind.Folder && location.Id == _folder.Id) ? RemoteNode.All : Unknown(positive);
        }

        return RemoteNode.Or(mine.Select(location => GmailLocation(location, _folder, positive)));
    }

    /// <summary>
    /// 使用標籤的帳號中，郵件（在 <paramref name="folder"/> 中被找到）在 <paramref name="location"/> 的條件：
    /// 資料夾由搜尋的資料夾直接決定；標籤與兩個檢視只含有副本在所有郵件的郵件，在所有郵件中寫成運算子。
    /// </summary>
    internal static RemoteNode GmailLocation(SearchLocation location, RemoteSearchFolder folder, bool positive)
    {
        bool inAllMail = folder.Role == CollectionRole.All;
        switch (location.Kind)
        {
            case SearchLocationKind.Folder:
                return location.Id == folder.Id ? RemoteNode.All : RemoteNode.None;
            case SearchLocationKind.View:
                // 兩個檢視都只含可見的郵件，也就是有副本在所有郵件的郵件
                if (!inAllMail)
                {
                    return RemoteNode.None;
                }

                return location.Role == SearchLocationRole.Starred ? new RemoteGmailLocation("is:starred") : RemoteNode.All;
            default:
                // 標籤：本機只算有副本在所有郵件的郵件
                if (!inAllMail)
                {
                    return RemoteNode.None;
                }

                return location.Role switch
                {
                    SearchLocationRole.Inbox => new RemoteGmailLocation("in:inbox"),
                    SearchLocationRole.Sent => new RemoteGmailLocation("in:sent"),
                    SearchLocationRole.Drafts => new RemoteGmailLocation("in:drafts"),
                    null => new RemoteGmailLocation("label:" + GmailRawQuery.Quote(location.Path, always: true)),
                    _ => Unknown(positive),
                };
        }
    }
}
