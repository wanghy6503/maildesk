namespace MailDesk.Core.Search;

/// <summary>詞項的欄位：決定詞項比對郵件的哪一部分，以及值要怎麼解讀。</summary>
public enum SearchField
{
    /// <summary>沒有欄位的文字：比對主旨、寄件者、收件者、內文與附件檔名。</summary>
    Text,

    /// <summary><c>from:</c>：寄件者。值含 <c>@</c> 而且沒有空白時是位址的相等比較，否則比對名稱與位址的文字。</summary>
    From,

    /// <summary><c>to:</c>：收件者（To、Cc、Bcc），值的解讀與 <see cref="From"/> 相同。</summary>
    To,

    /// <summary><c>cc:</c>：副本（只有 Cc），值的解讀與 <see cref="From"/> 相同。</summary>
    Cc,

    /// <summary><c>subject:</c>：只比對主旨。</summary>
    Subject,

    /// <summary><c>body:</c>：只比對內文。</summary>
    Body,

    /// <summary><c>filename:</c>：只比對附件檔名。</summary>
    FileName,

    /// <summary><c>in:</c> 或 <c>label:</c>：郵件所在的資料夾、標籤或檢視（角色名稱、完整路徑或顯示名稱）。</summary>
    Location,

    /// <summary><c>is:</c>：郵件的狀態，值是 <c>unread</c>、<c>read</c>、<c>starred</c>、<c>unstarred</c> 或 <c>draft</c>。</summary>
    Is,

    /// <summary><c>has:</c>：值只有 <c>attachment</c>。</summary>
    Has,

    /// <summary><c>after:</c> 或 <c>since:</c>：收信時間在這一天（本機時區的 0 時）或之後。</summary>
    After,

    /// <summary><c>before:</c>：收信時間在這一天（本機時區的 0 時）之前。</summary>
    Before,

    /// <summary><c>newer_than:</c>：收信時間在今天往前推算的那一天的 0 時或之後。</summary>
    NewerThan,

    /// <summary><c>older_than:</c>：收信時間在今天往前推算的那一天的 0 時之前。</summary>
    OlderThan,

    /// <summary><c>larger:</c>：郵件的大小大於這個位元組數。</summary>
    Larger,

    /// <summary><c>smaller:</c>：郵件的大小小於這個位元組數。</summary>
    Smaller,

    /// <summary><c>account:</c>：帳號的電子郵件位址或名稱（不分大小寫）。</summary>
    Account,
}

/// <summary>
/// 查詢的語法樹節點：詞項、否定、AND 與 OR。語法樹是不可變的值，兩棵結構與內容都相同的樹相等。
/// </summary>
/// <remarks>
/// AND 與 OR 的運算元至少兩個，而且不直接含有同一種運算子（連續的同一運算子一律攤平），
/// 所以同一個查詢只有一種語法樹，轉回的查詢文字再解析也得到同一棵樹（<see cref="ToQueryText"/>）。
/// 節點以參照識別「樹中的哪一個位置」（<see cref="Remove"/>），所以同一棵樹中不要重複使用同一個實例。
/// </remarks>
public abstract record SearchNode
{
    private protected SearchNode()
    {
    }

    /// <summary>
    /// 正規的查詢文字：欄位名稱一律小寫、<c>label:</c> 寫成 <c>in:</c>、<c>since:</c> 寫成 <c>after:</c>、欄位群組展開、
    /// 否定寫成前置的 <c>-</c>、AND 以空白連接、OR 寫成大寫的 <c>OR</c>，只在 AND 中的 OR 與否定的 AND、OR 加上括號。
    /// 片語以雙引號包住，其中的 <c>\</c> 與 <c>"</c> 前面加上 <c>\</c>。
    /// 以 <see cref="SearchQueryParser.Parse"/> 解析這個文字得到與這個節點相等的語法樹，而且不需要任何修正。
    /// </summary>
    public string ToQueryText() => SearchQueryFormatter.Format(this);

    /// <summary>可以成為條件 token 的詞項，依它們在查詢文字中的順序。</summary>
    /// <remarks>
    /// 文字詞項以外的詞項都是條件（欄位、位置、狀態、時間、大小、帳號與附件）。直接在否定之下的詞項，
    /// token 的 <see cref="SearchConditionToken.Node"/> 是那個否定，移除 token 時連同否定一起去掉。
    /// </remarks>
    public IReadOnlyList<SearchConditionToken> Conditions()
    {
        var tokens = new List<SearchConditionToken>();
        Collect(this, tokens);
        return tokens;

        static void Collect(SearchNode node, List<SearchConditionToken> tokens)
        {
            switch (node)
            {
                case SearchTerm term when term.Field != SearchField.Text:
                    tokens.Add(new SearchConditionToken(term, IsNegated: false, term));
                    break;
                case SearchNot { Operand: SearchTerm term } not when term.Field != SearchField.Text:
                    tokens.Add(new SearchConditionToken(term, IsNegated: true, not));
                    break;
                case SearchNot not:
                    Collect(not.Operand, tokens);
                    break;
                case SearchGroup group:
                    foreach (SearchNode operand in group.Operands)
                    {
                        Collect(operand, tokens);
                    }

                    break;
            }
        }
    }

    /// <summary>
    /// 去掉樹中的 <paramref name="target"/>（以參照比對，不以值比對）後的新語法樹：只剩一個運算元的 AND 與 OR 由那個運算元取代，
    /// 運算元被去掉的否定一併去掉，結果仍是攤平的。原本的樹不改變。
    /// </summary>
    /// <param name="target">這棵樹中的一個節點，通常取自 <see cref="Conditions"/> 的 <see cref="SearchConditionToken.Node"/>。</param>
    /// <returns>新的語法樹；去掉之後沒有任何節點（<paramref name="target"/> 就是整棵樹）時為 <see langword="null"/>。</returns>
    /// <exception cref="ArgumentException"><paramref name="target"/> 不是這棵樹中的節點。</exception>
    public SearchNode? Remove(SearchNode target)
    {
        ArgumentNullException.ThrowIfNull(target);
        (bool found, SearchNode? result) = Without(this, target);
        return found ? result : throw new ArgumentException("The node is not part of this query.", nameof(target));

        static (bool Found, SearchNode? Result) Without(SearchNode node, SearchNode target)
        {
            if (ReferenceEquals(node, target))
            {
                return (true, null);
            }

            switch (node)
            {
                case SearchNot not:
                    (bool found, SearchNode? operand) = Without(not.Operand, target);
                    return found ? (true, operand is null ? null : new SearchNot(operand)) : (false, node);
                case SearchGroup group:
                    for (int i = 0; i < group.Operands.Count; i++)
                    {
                        (bool inner, SearchNode? replaced) = Without(group.Operands[i], target);
                        if (!inner)
                        {
                            continue;
                        }

                        List<SearchNode> operands = [.. group.Operands];
                        if (replaced is null)
                        {
                            operands.RemoveAt(i);
                        }
                        else
                        {
                            operands[i] = replaced;
                        }

                        return (true, group is SearchAnd ? SearchAnd.Combine(operands) : SearchOr.Combine(operands));
                    }

                    return (false, node);
                default:
                    return (false, node);
            }
        }
    }

    /// <summary>正規的查詢文字（<see cref="ToQueryText"/>）。</summary>
    public sealed override string ToString() => ToQueryText();
}

/// <summary>一個詞項：欄位、值與是否為片語。</summary>
/// <remarks>
/// 片語是以雙引號寫成的值，可以含有空白與任何符號。不是片語的值必須能不加引號地寫回查詢文字：
/// 不含空白與括號、不以雙引號開頭；文字詞項另外不能以 <c>-</c> 開頭（單獨一個 <c>-</c> 除外）、
/// 不能是全大寫的 <c>AND</c>、<c>OR</c>、<c>NOT</c>，也不能看起來像欄位（英文字母開頭的名稱接冒號；未知名稱的網址 <c>://</c> 除外）。
/// </remarks>
public sealed record SearchTerm : SearchNode
{
    /// <param name="field">欄位。</param>
    /// <param name="value">
    /// 值；不能是空字串或只有空白。<see cref="SearchField.Is"/> 與 <see cref="SearchField.Has"/> 的值去掉前後的空白並轉為小寫，
    /// <c>attachments</c> 視為 <c>attachment</c>。
    /// </param>
    /// <param name="isPhrase">值以雙引號寫成。</param>
    /// <exception cref="ArgumentException">值是空的，或不是片語卻不能不加引號地寫回查詢文字。</exception>
    public SearchTerm(SearchField field, string value, bool isPhrase = false)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("A search term needs a value.", nameof(value));
        }

        if (field is SearchField.Is or SearchField.Has)
        {
            value = value.Trim().ToLowerInvariant();
            if (field == SearchField.Has && value == "attachments")
            {
                value = "attachment";
            }
        }

        if (!isPhrase && !SearchQueryFormatter.CanWriteBare(field, value))
        {
            throw new ArgumentException("The value must be a phrase to be written back into a query.", nameof(value));
        }

        Field = field;
        Value = value;
        IsPhrase = isPhrase;
    }

    public SearchField Field { get; }

    public string Value { get; }

    /// <summary>值以雙引號寫成：其中的空白屬於這個值，文字詞項不再以空白切成多個詞。</summary>
    public bool IsPhrase { get; }
}

/// <summary>否定：郵件不符合運算元。</summary>
public sealed record SearchNot : SearchNode
{
    public SearchNot(SearchNode operand)
    {
        ArgumentNullException.ThrowIfNull(operand);
        Operand = operand;
    }

    public SearchNode Operand { get; }
}

/// <summary>AND 與 OR 的共同部分：至少兩個運算元，依查詢文字中的順序。</summary>
public abstract record SearchGroup : SearchNode
{
    private readonly SearchNode[] _operands;

    private protected SearchGroup(IEnumerable<SearchNode> operands)
    {
        ArgumentNullException.ThrowIfNull(operands);
        _operands = [.. operands];
        if (_operands.Length < 2)
        {
            throw new ArgumentException("An AND or OR needs at least two operands.", nameof(operands));
        }

        foreach (SearchNode operand in _operands)
        {
            ArgumentNullException.ThrowIfNull(operand, nameof(operands));
            if (operand.GetType() == GetType())
            {
                throw new ArgumentException("Nested operands of the same operator must be flattened.", nameof(operands));
            }
        }
    }

    public IReadOnlyList<SearchNode> Operands => _operands;

    public virtual bool Equals(SearchGroup? other) =>
        other is not null && other.GetType() == GetType() && _operands.AsSpan().SequenceEqual(other._operands);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(GetType());
        foreach (SearchNode operand in _operands)
        {
            hash.Add(operand);
        }

        return hash.ToHashCode();
    }
}

/// <summary>AND：郵件符合每一個運算元。</summary>
public sealed record SearchAnd : SearchGroup
{
    /// <exception cref="ArgumentException">運算元少於兩個，或有運算元本身是 AND。</exception>
    public SearchAnd(IEnumerable<SearchNode> operands)
        : base(operands)
    {
    }

    /// <summary>以 AND 連接：運算元中的 AND 攤平；只有一個運算元時就是它；沒有運算元時為 <see langword="null"/>。</summary>
    public static SearchNode? Combine(IEnumerable<SearchNode> operands)
    {
        ArgumentNullException.ThrowIfNull(operands);
        List<SearchNode> flat = [.. operands.SelectMany(o => o is SearchAnd nested ? nested.Operands : [o])];
        return flat.Count switch
        {
            0 => null,
            1 => flat[0],
            _ => new SearchAnd(flat),
        };
    }

    public bool Equals(SearchAnd? other) => base.Equals(other);

    public override int GetHashCode() => base.GetHashCode();
}

/// <summary>OR：郵件符合至少一個運算元。</summary>
public sealed record SearchOr : SearchGroup
{
    /// <exception cref="ArgumentException">運算元少於兩個，或有運算元本身是 OR。</exception>
    public SearchOr(IEnumerable<SearchNode> operands)
        : base(operands)
    {
    }

    /// <summary>以 OR 連接：運算元中的 OR 攤平；只有一個運算元時就是它；沒有運算元時為 <see langword="null"/>。</summary>
    public static SearchNode? Combine(IEnumerable<SearchNode> operands)
    {
        ArgumentNullException.ThrowIfNull(operands);
        List<SearchNode> flat = [.. operands.SelectMany(o => o is SearchOr nested ? nested.Operands : [o])];
        return flat.Count switch
        {
            0 => null,
            1 => flat[0],
            _ => new SearchOr(flat),
        };
    }

    public bool Equals(SearchOr? other) => base.Equals(other);

    public override int GetHashCode() => base.GetHashCode();
}

/// <summary>可以在搜尋欄顯示為可移除 token 的條件。</summary>
/// <param name="Term">條件的詞項。</param>
/// <param name="IsNegated">詞項直接在否定之下。</param>
/// <param name="Node">移除這個 token 時要從語法樹去掉的節點：否定時是那個否定，否則是詞項本身。</param>
public sealed record SearchConditionToken(SearchTerm Term, bool IsNegated, SearchNode Node);
