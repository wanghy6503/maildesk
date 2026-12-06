using System.Globalization;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Storage.Search;

/// <summary>
/// 對 <c>message m</c> 的一列郵件求值的 SQL 條件；常數的條件沒有 SQL。每個條件只會是真或假（不會是 NULL），
/// 所以否定的結果就是補集。
/// </summary>
internal readonly record struct SearchPredicate(string? Sql, bool Value)
{
    public static readonly SearchPredicate True = new(null, true);

    public static readonly SearchPredicate False = new(null, false);

    public bool IsConstant => Sql is null;

    public static SearchPredicate Of(string sql) => new(sql, false);

    public static SearchPredicate And(IEnumerable<SearchPredicate> predicates)
    {
        var parts = new List<string>();
        foreach (SearchPredicate predicate in predicates)
        {
            if (predicate.IsConstant)
            {
                if (!predicate.Value)
                {
                    return False;
                }

                continue;
            }

            parts.Add(predicate.Sql!);
        }

        return parts.Count switch
        {
            0 => True,
            1 => Of(parts[0]),
            _ => Of("(" + string.Join(" AND ", parts) + ")"),
        };
    }

    public static SearchPredicate Or(IEnumerable<SearchPredicate> predicates)
    {
        var parts = new List<string>();
        foreach (SearchPredicate predicate in predicates)
        {
            if (predicate.IsConstant)
            {
                if (predicate.Value)
                {
                    return True;
                }

                continue;
            }

            parts.Add(predicate.Sql!);
        }

        return parts.Count switch
        {
            0 => False,
            1 => Of(parts[0]),
            _ => Of("(" + string.Join(" OR ", parts) + ")"),
        };
    }

    public static SearchPredicate Not(SearchPredicate predicate) =>
        predicate.IsConstant ? new SearchPredicate(null, !predicate.Value) : Of("NOT (" + predicate.Sql + ")");
}

/// <summary>
/// 有未結束操作的郵件的有效成員關係：郵件與它投影後所在的資料夾與標籤。位置的條件對這些郵件改用投影的結果，
/// 其他郵件直接以已確認的副本與標籤指派判斷。
/// </summary>
/// <param name="Messages">有未結束操作的郵件，JSON 陣列。</param>
/// <param name="Memberships">每一組 <c>[郵件, 集合]</c>，JSON 陣列。</param>
internal sealed record PendingMemberships(string Messages, string Memberships)
{
    public static readonly PendingMemberships None = new("[]", "[]");

    public bool IsEmpty => Messages == "[]";
}

/// <summary>
/// 把語法樹轉成對郵件求值的 SQL 條件，值一律以參數傳遞。文字依路由交給兩個索引（簡繁通用開啟時另外比對正規化的值與變體索引），
/// 欄位以 FTS5 的欄位篩選，完整位址先以索引縮小範圍再以郵件的位址 JSON 做相等比較，結構化條件以郵件的欄位表達。
/// </summary>
internal sealed class SearchPredicateBuilder
{
    /// <summary>識別碼範圍的下限（含）的參數名稱，只在 <see cref="Windowed"/> 時使用。</summary>
    public const string WindowLow = "@window_low";

    /// <summary>識別碼範圍的上限（含）的參數名稱，只在 <see cref="Windowed"/> 時使用。</summary>
    public const string WindowHigh = "@window_high";

    private const string MainUnigram = "search_unigram";
    private const string MainTrigram = "search_trigram";
    private const string VariantUnigram = "search_variant_unigram";
    private const string VariantTrigram = "search_variant_trigram";

    private readonly SearchCatalog _catalog;
    private readonly ISearchTextNormalizer _normalizer;
    private readonly DateOnly _today;
    private readonly TimeZoneInfo _zone;
    private readonly PendingMemberships _pending;
    private readonly bool _structuredOnly;

    /// <param name="catalog">位置與帳號。</param>
    /// <param name="normalizer">簡繁通用的正規化。</param>
    /// <param name="today">本機時區的今天，用於相對時間與 <c>today</c>、<c>yesterday</c>。</param>
    /// <param name="zone">本機時區：日期的界線是它的 0 時。</param>
    /// <param name="pending">有未結束操作的郵件的有效成員關係。</param>
    /// <param name="structuredOnly">
    /// 只保留結構化條件（涵蓋範圍用）：文字與欄位詞項視為不加限制，含有它們的否定也視為不加限制，所以結果是完整條件的超集合。
    /// </param>
    public SearchPredicateBuilder(SearchCatalog catalog, ISearchTextNormalizer normalizer, DateOnly today, TimeZoneInfo zone, PendingMemberships pending, bool structuredOnly)
    {
        _catalog = catalog;
        _normalizer = normalizer;
        _today = today;
        _zone = zone;
        _pending = pending;
        _structuredOnly = structuredOnly;
    }

    /// <summary>條件用到的參數，依名稱。</summary>
    public Dictionary<string, object> Parameters { get; } = [];

    /// <summary>
    /// 為真時每個全文索引的子查詢只取 rowid（郵件識別碼）在 <see cref="WindowLow"/> 與 <see cref="WindowHigh"/> 之間的命中，
    /// 兩個參數由呼叫端繫結。呼叫端以一段一段的識別碼範圍重複執行同一個條件時，FTS5 只讀那一段的命中，不必每次取出全部。
    /// </summary>
    public bool Windowed { get; init; }

    /// <summary>
    /// 節點的條件。沒有任何可以搜尋的內容的文字詞項（例如只有標點）被略過：它從所在的 AND、OR 與否定中去掉，
    /// 整棵樹都被略過時傳回 <see langword="null"/>（沒有任何實際的條件）。
    /// </summary>
    public SearchPredicate? Build(SearchNode node) => node switch
    {
        SearchTerm term => Term(term),
        SearchNot not when _structuredOnly && HasText(not.Operand) => SearchPredicate.True,
        SearchNot not => Build(not.Operand) is { } operand ? SearchPredicate.Not(operand) : null,
        SearchAnd and => Combine(and.Operands, SearchPredicate.And),
        SearchOr or => Combine(or.Operands, SearchPredicate.Or),
        _ => throw new ArgumentOutOfRangeException(nameof(node), node.GetType(), null),
    };

    private SearchPredicate? Combine(IReadOnlyList<SearchNode> operands, Func<IEnumerable<SearchPredicate>, SearchPredicate> combine)
    {
        List<SearchPredicate> built = [.. operands.Select(Build).OfType<SearchPredicate>()];
        return built.Count == 0 ? null : combine(built);
    }

    /// <summary>不是在否定之下（或在偶數層否定之下）的 <c>in:</c> 有沒有指向垃圾桶或垃圾郵件。</summary>
    public static bool PointsToTrashOrSpam(SearchNode node, SearchLocationCatalog locations, bool negated = false) => node switch
    {
        SearchTerm { Field: SearchField.Location } term => !negated && locations.Resolve(term.Value).Any(l => l.Role is SearchLocationRole.Trash or SearchLocationRole.Spam),
        SearchNot not => PointsToTrashOrSpam(not.Operand, locations, !negated),
        SearchGroup group => group.Operands.Any(o => PointsToTrashOrSpam(o, locations, negated)),
        _ => false,
    };

    /// <summary>語法樹中有沒有 <c>in:</c>，需要時才計算有未結束操作的郵件的成員關係。</summary>
    public static bool HasLocation(SearchNode node) => node switch
    {
        SearchTerm term => term.Field == SearchField.Location,
        SearchNot not => HasLocation(not.Operand),
        SearchGroup group => group.Operands.Any(HasLocation),
        _ => false,
    };

    private static bool IsText(SearchField field) =>
        field is SearchField.Text or SearchField.From or SearchField.To or SearchField.Cc or SearchField.Subject or SearchField.Body or SearchField.FileName;

    private static bool HasText(SearchNode node) => node switch
    {
        SearchTerm term => IsText(term.Field),
        SearchNot not => HasText(not.Operand),
        SearchGroup group => group.Operands.Any(HasText),
        _ => false,
    };

    private SearchPredicate? Term(SearchTerm term)
    {
        if (_structuredOnly && IsText(term.Field))
        {
            return SearchPredicate.True;
        }

        string value = term.Value;
        switch (term.Field)
        {
            case SearchField.Text:
                return Text(value, term.IsPhrase, mainColumns: null, variantColumns: null, variants: true);
            case SearchField.Subject:
                return Text(value, term.IsPhrase, ["subject"], ["subject"], variants: true);
            case SearchField.Body:
                return Text(value, term.IsPhrase, ["body"], ["body"], variants: true);
            case SearchField.FileName:
                return Text(value, term.IsPhrase, ["attachments"], ["attachments"], variants: true);
            case SearchField.From or SearchField.To or SearchField.Cc when IsAddress(value):
                return Address(term.Field, value.Trim());
            case SearchField.From:
                return Text(value, term.IsPhrase, ["sender"], null, variants: false);
            case SearchField.To:
                return Text(value, term.IsPhrase, ["recipients"], null, variants: false);
            case SearchField.Cc:
                return CcText(value, term.IsPhrase);
            case SearchField.Location:
                return Location(value);
            case SearchField.Is:
                return SearchPredicate.Of(value switch
                {
                    "unread" => "m.is_unread = 1",
                    "read" => "m.is_unread = 0",
                    "starred" => "m.is_starred = 1",
                    "unstarred" => "m.is_starred = 0",
                    "draft" => "m.is_draft = 1",
                    _ => throw new InvalidOperationException("The query was not validated."),
                });
            case SearchField.Has:
                return SearchPredicate.Of("m.has_attachments = 1");
            case SearchField.After or SearchField.Before:
                return Time(term.Field == SearchField.After, Parse<SearchDate>(value, SearchValues.TryParseDate).Resolve(_today));
            case SearchField.NewerThan or SearchField.OlderThan:
                return Time(term.Field == SearchField.NewerThan, Parse<SearchRelativeTime>(value, SearchValues.TryParseRelativeTime).Start(_today));
            case SearchField.Larger:
                return SearchPredicate.Of($"(m.size IS NOT NULL AND m.size > {Parameter(Parse<long>(value, SearchValues.TryParseSize))})");
            case SearchField.Smaller:
                return SearchPredicate.Of($"(m.size IS NOT NULL AND m.size < {Parameter(Parse<long>(value, SearchValues.TryParseSize))})");
            case SearchField.Account:
                return Account(value);
            default:
                throw new ArgumentOutOfRangeException(nameof(term), term.Field, null);
        }
    }

    private delegate bool TryParser<T>(string value, out T result);

    private static T Parse<T>(string value, TryParser<T> parse) =>
        parse(value, out T result) ? result : throw new InvalidOperationException("The query was not validated.");

    /// <summary>值含 <c>@</c> 而且沒有空白：位址的相等比較。</summary>
    private static bool IsAddress(string value)
    {
        string trimmed = value.Trim();
        return trimmed.Contains('@', StringComparison.Ordinal) && !trimmed.Any(char.IsWhiteSpace);
    }

    /// <summary>
    /// 文字比對：主要索引符合原文值；簡繁通用開啟時另外是主要索引符合正規化值、或變體索引符合正規化值（只在變體有對應欄位時）。
    /// 正規化的結果與原文相同時（正規化傳回 <see langword="null"/> 但有變體版本），正規化值就是原文值：
    /// 以台灣用語輸入時，簡體原文的郵件由變體索引找到。原文沒有任何可以搜尋的內容（例如只有標點）時略過這個詞項（傳回 <see langword="null"/>）。
    /// </summary>
    private SearchPredicate? Text(string value, bool isPhrase, string[]? mainColumns, string[]? variantColumns, bool variants)
    {
        RoutedText original = SearchRouting.Route(value, isPhrase);
        if (original.IsEmpty)
        {
            return null;
        }

        var alternatives = new List<SearchPredicate> { Index(original, MainUnigram, MainTrigram, mainColumns) };
        if (_normalizer.VariantsVersion is not null)
        {
            RoutedText normalized = _normalizer.Normalize(value) is { } text ? SearchRouting.Route(text, isPhrase) : original;
            if (!normalized.IsEmpty)
            {
                if (!ReferenceEquals(normalized, original))
                {
                    alternatives.Add(Index(normalized, MainUnigram, MainTrigram, mainColumns));
                }

                if (variants)
                {
                    alternatives.Add(Index(normalized, VariantUnigram, VariantTrigram, variantColumns));
                }
            }
        }

        return SearchPredicate.Or(alternatives);
    }

    /// <summary>郵件在一對索引中符合所有的片語；有欄位時每個片語都只比對那些欄位。</summary>
    private SearchPredicate Index(RoutedText routed, string unigram, string trigram, string[]? columns)
    {
        var parts = new List<SearchPredicate>();
        if (routed.Unigram.Count > 0)
        {
            parts.Add(Match(unigram, routed.Unigram, columns));
        }

        if (routed.Trigram.Count > 0)
        {
            parts.Add(Match(trigram, routed.Trigram, columns));
        }

        return SearchPredicate.And(parts);
    }

    private SearchPredicate Match(string table, IReadOnlyList<string> phrases, string[]? columns)
    {
        string filter = columns is null ? string.Empty : "{" + string.Join(' ', columns) + "} : ";
        string expression = string.Join(' ', phrases.Select(phrase => filter + phrase));
        string window = Windowed ? $" AND rowid BETWEEN {WindowLow} AND {WindowHigh}" : string.Empty;
        return SearchPredicate.Of($"m.id IN (SELECT rowid FROM {table} WHERE {table} MATCH {Parameter(expression)}{window})");
    }

    /// <summary>
    /// 完整位址：先以位址文字在索引的寄件者或收件者欄位縮小範圍，再以郵件位址的 JSON 做相等比較（不分大小寫）。
    /// <c>to:</c> 的對象是 To、Cc、Bcc，<c>cc:</c> 只有 Cc。
    /// </summary>
    private SearchPredicate Address(SearchField field, string address)
    {
        SearchPredicate narrow = Index(SearchRouting.Route(address, isPhrase: true), MainUnigram, MainTrigram, [field == SearchField.From ? "sender" : "recipients"]);
        string[] paths = field switch
        {
            SearchField.From => ["$.from"],
            SearchField.To => ["$.to", "$.cc", "$.bcc"],
            _ => ["$.cc"],
        };
        string parameter = Parameter(address.ToLowerInvariant());
        string exists = string.Join(
            " UNION ALL ",
            paths.Select(path => $"SELECT 1 FROM json_each(m.addresses, '{path}') WHERE lower(json_extract(value, '$.address')) = {parameter}"));
        return SearchPredicate.And([narrow, SearchPredicate.Of($"EXISTS ({exists})")]);
    }

    /// <summary>
    /// <c>cc:</c> 的文字：索引的收件者欄位同時含有 To、Cc、Bcc，所以先以它縮小範圍，再確認原文值（或正規化值）的每個片段
    /// 都出現在同一個 Cc 位址的名稱或位址中（不分大小寫的子字串）。
    /// </summary>
    private SearchPredicate? CcText(string value, bool isPhrase)
    {
        if (Text(value, isPhrase, ["recipients"], null, variants: false) is not { } match)
        {
            return null;
        }

        var verified = new List<SearchPredicate> { InCc(SearchRouting.Pieces(value)) };
        if (_normalizer.Normalize(value) is { } normalized)
        {
            verified.Add(InCc(SearchRouting.Pieces(normalized)));
        }

        return SearchPredicate.And([match, SearchPredicate.Or(verified)]);
    }

    private SearchPredicate InCc(IReadOnlyList<string> pieces)
    {
        if (pieces.Count == 0)
        {
            return SearchPredicate.True;
        }

        const string Haystack = "lower(coalesce(json_extract(value, '$.name'), '') || ' ' || coalesce(json_extract(value, '$.address'), ''))";
        string conditions = string.Join(" AND ", pieces.Select(piece => $"instr({Haystack}, {Parameter(piece)}) > 0"));
        return SearchPredicate.Of($"EXISTS (SELECT 1 FROM json_each(m.addresses, '$.cc') WHERE {conditions})");
    }

    /// <summary>
    /// 位置：郵件在對到的任何一個集合中。資料夾是有副本；標籤是郵件有副本在所有郵件資料夾而且帶有那個標籤；
    /// 星號檢視是可見而且有星號；所有郵件檢視是可見；草稿角色的集合另外包含編輯中草稿的本機草稿郵件。
    /// 有未結束操作的郵件以投影後的有效副本與有效標籤判斷資料夾與標籤。
    /// </summary>
    private SearchPredicate Location(string value)
    {
        IReadOnlyList<SearchLocation> locations = _catalog.Locations.Resolve(value);
        long[] folders = [.. locations.Where(l => l.Kind == SearchLocationKind.Folder).Select(l => l.Id.Value)];
        long[] labels = [.. locations.Where(l => l.Kind == SearchLocationKind.Label).Select(l => l.Id.Value)];
        long[] starred = [.. locations.Where(l => l.Kind == SearchLocationKind.View && l.Role == SearchLocationRole.Starred).Select(l => l.Account.Value)];
        long[] all = [.. locations.Where(l => l.Kind == SearchLocationKind.View && l.Role == SearchLocationRole.All).Select(l => l.Account.Value)];
        long[] drafts = [.. locations.Where(l => l.Kind != SearchLocationKind.View && l.Role == SearchLocationRole.Drafts).Select(l => l.Account.Value)];

        var alternatives = new List<SearchPredicate>();
        if (folders.Length > 0 || labels.Length > 0)
        {
            alternatives.Add(Collections(folders, labels));
        }

        if (starred.Length > 0)
        {
            alternatives.Add(SearchPredicate.Of($"(m.is_visible = 1 AND m.is_starred = 1 AND m.account_id IN (SELECT value FROM json_each({Parameter(MailSql.JsonArray(starred))})))"));
        }

        if (all.Length > 0)
        {
            alternatives.Add(SearchPredicate.Of($"(m.is_visible = 1 AND m.account_id IN (SELECT value FROM json_each({Parameter(MailSql.JsonArray(all))})))"));
        }

        if (drafts.Length > 0)
        {
            alternatives.Add(SearchPredicate.Of(
                $"(m.account_id IN (SELECT value FROM json_each({Parameter(MailSql.JsonArray(drafts))})) AND EXISTS (SELECT 1 FROM draft d WHERE d.message_id = m.id AND d.state = 'editing'))"));
        }

        return SearchPredicate.Or(alternatives);
    }

    private SearchPredicate Collections(long[] folders, long[] labels)
    {
        var confirmed = new List<SearchPredicate>();
        if (folders.Length > 0)
        {
            confirmed.Add(SearchPredicate.Of(
                $"EXISTS (SELECT 1 FROM placement p WHERE p.message_id = m.id AND p.folder_id IN (SELECT value FROM json_each({Parameter(MailSql.JsonArray(folders))})))"));
        }

        if (labels.Length > 0)
        {
            confirmed.Add(SearchPredicate.Of(
                $"(EXISTS (SELECT 1 FROM message_label ml WHERE ml.message_id = m.id AND ml.label_id IN (SELECT value FROM json_each({Parameter(MailSql.JsonArray(labels))})))"
                + $" AND EXISTS (SELECT 1 FROM placement p JOIN folder f ON f.id = p.folder_id WHERE p.message_id = m.id AND f.role = '{MailSql.AllRole}'))"));
        }

        SearchPredicate confirmedPredicate = SearchPredicate.Or(confirmed);
        if (_pending.IsEmpty)
        {
            return confirmedPredicate;
        }

        string collections = Parameter(MailSql.JsonArray([.. folders, .. labels]));
        return SearchPredicate.Of(
            $"(CASE WHEN m.id IN (SELECT value FROM json_each({Parameter(_pending.Messages)}))"
            + $" THEN EXISTS (SELECT 1 FROM json_each({Parameter(_pending.Memberships)}) WHERE json_extract(value, '$[0]') = m.id AND json_extract(value, '$[1]') IN (SELECT value FROM json_each({collections})))"
            + $" ELSE {confirmedPredicate.Sql} END)");
    }

    /// <summary>收信時間在那一天的本機 0 時或之後（<paramref name="atOrAfter"/>），或之前。</summary>
    private SearchPredicate Time(bool atOrAfter, DateOnly day)
    {
        long bound = SearchValues.StartOfDay(day, _zone).ToUnixTimeMilliseconds();
        return SearchPredicate.Of($"m.received_at {(atOrAfter ? ">=" : "<")} {Parameter(bound)}");
    }

    /// <summary>帳號的電子郵件位址或名稱相等（不分大小寫）；對不到任何帳號時沒有郵件符合。</summary>
    private SearchPredicate Account(string value)
    {
        string key = value.Trim();
        long[] accounts = [.. _catalog.Accounts
            .Where(a => a.Address.Equals(key, StringComparison.OrdinalIgnoreCase) || a.Name.Equals(key, StringComparison.OrdinalIgnoreCase))
            .Select(a => a.Id.Value)];
        return accounts.Length == 0
            ? SearchPredicate.False
            : SearchPredicate.Of($"m.account_id IN (SELECT value FROM json_each({Parameter(MailSql.JsonArray(accounts))}))");
    }

    private string Parameter(object value)
    {
        string name = "@p" + Parameters.Count.ToString(CultureInfo.InvariantCulture);
        Parameters[name] = value;
        return name;
    }
}
