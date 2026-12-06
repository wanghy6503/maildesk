using System.Globalization;
using MailDesk.Core.Compose.Recipients;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Presentation.Mailbox;

namespace MailDesk.Presentation.Search;

/// <summary>建議的來源。</summary>
public enum SearchSuggestionKind
{
    /// <summary>最近的搜尋：採用時在它的範圍執行它的查詢。</summary>
    RecentSearch,

    /// <summary>清除最近的搜尋。</summary>
    ClearRecentSearches,

    /// <summary>空白時的運算子提示，例如 <c>from:</c>、<c>has:attachment</c>。</summary>
    Operator,

    /// <summary>補全正在輸入的欄位名稱。</summary>
    FieldName,

    /// <summary>收件者歷史中的聯絡人（<c>from:</c>、<c>to:</c>、<c>cc:</c> 的值，或兩個字元以上的自由文字）。</summary>
    Contact,

    /// <summary><c>in:</c>、<c>label:</c> 的資料夾、標籤或檢視。</summary>
    Location,

    /// <summary><c>after:</c>、<c>before:</c> 的日期。</summary>
    Date,

    /// <summary><c>is:</c>、<c>has:</c> 的狀態。</summary>
    State,
}

/// <summary>一項建議。</summary>
/// <param name="Kind">來源。</param>
/// <param name="Label">顯示的文字。</param>
/// <param name="Detail">補充說明（例如聯絡人的位址、欄位的意思）；沒有時為 <see langword="null"/>。</param>
/// <param name="Text">採用之後搜尋欄的完整文字。</param>
/// <param name="Executes">採用之後立即搜尋；為否時（例如補全欄位名稱）只把文字放進搜尋欄，繼續輸入。</param>
public sealed record SearchSuggestion(SearchSuggestionKind Kind, string Label, string? Detail, string Text, bool Executes)
{
    /// <summary>最近的搜尋執行時的範圍；其他來源為 <see langword="null"/>。</summary>
    public MailboxView? Scope { get; init; }

    /// <summary>清單項目與輔助技術讀出的文字：顯示的文字與補充說明。</summary>
    public override string ToString() => Detail is null ? Label : Label + " (" + Detail + ")";
}

/// <summary>
/// 依搜尋欄的文字產生建議（最多 <see cref="MaxSuggestions"/> 項）。只看文字結尾正在輸入的詞：
/// 空白時是最近的搜尋與運算子提示；正在輸入欄位名稱時補全欄位；<c>from:</c>、<c>to:</c>、<c>cc:</c> 的值是聯絡人（依往來頻率），
/// <c>in:</c>、<c>label:</c> 的值是資料夾與標籤（依資料夾窗格的順序），<c>after:</c>、<c>before:</c> 的值是日期；
/// 兩個字元以上的自由文字另外列出符合的聯絡人。
/// </summary>
/// <remarks>可以在任何執行緒上呼叫；聯絡人與最近的搜尋的讀取可以取消。</remarks>
public sealed class SearchSuggestionEngine
{
    /// <summary>建議清單最多的項目數。</summary>
    public const int MaxSuggestions = 8;

    /// <summary>空白時最多列出的最近的搜尋（其餘位置留給清除與運算子提示）。</summary>
    public const int MaxRecentSuggestions = 5;

    private static readonly string[] OperatorHints = ["from:", "to:", "subject:", "in:", "after:", "before:", "has:attachment", "is:unread"];

    private static readonly string[] States = ["unread", "read", "starred", "unstarred", "draft"];

    private readonly IRecipientSuggestions? _contacts;
    private readonly IRecentSearchStore? _recents;
    private readonly TimeProvider _time;

    /// <param name="contacts">收件者歷史；沒有時（例如範例資料）不建議聯絡人。</param>
    /// <param name="recents">最近的搜尋；沒有時不列出最近的搜尋。</param>
    /// <param name="time">日期建議以它的「今天」與時區為準。</param>
    public SearchSuggestionEngine(IRecipientSuggestions? contacts, IRecentSearchStore? recents, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        _contacts = contacts;
        _recents = recents;
        _time = time;
    }

    /// <summary>文字的建議。</summary>
    /// <param name="text">搜尋欄目前的文字（不含組字中的文字）。</param>
    /// <param name="scope">搜尋的範圍；聯絡人只取範圍中的帳號（所有帳號時取全部）。</param>
    /// <param name="directory">導覽的快照，供資料夾與帳號的名稱；還沒有時不建議資料夾，聯絡人取空的帳號清單。</param>
    /// <param name="cancellationToken">取消時擲出 <see cref="OperationCanceledException"/>。</param>
    public async Task<IReadOnlyList<SearchSuggestion>> SuggestAsync(string text, MailboxView scope, MailboxDirectory? directory, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(scope);
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(text))
        {
            return await EmptyAsync(directory, cancellationToken).ConfigureAwait(false);
        }

        int start = CurrentWordStart(text);
        string prefix = text[..start];
        string word = text[start..];
        if (word.Length == 0)
        {
            return [];
        }

        string negation = word.StartsWith('-') ? "-" : string.Empty;
        string body = word[negation.Length..];
        int colon = body.IndexOf(':', StringComparison.Ordinal);
        if (colon > 0 && SearchFieldNames.TryParse(body[..colon], out SearchField field))
        {
            string value = body[(colon + 1)..].Trim('"');
            string Replace(SearchField f, string v) => prefix + negation + Term(f, v).ToQueryText() + " ";
            return field switch
            {
                SearchField.From or SearchField.To or SearchField.Cc when value.Length > 0 =>
                    [.. (await ContactsAsync(value, scope, directory, cancellationToken).ConfigureAwait(false))
                        .Select(c => new SearchSuggestion(SearchSuggestionKind.Contact, c.Label, c.Detail, Replace(field, c.Address), Executes: true))],
                SearchField.Location => [.. Locations(directory, value).Select(l => new SearchSuggestion(SearchSuggestionKind.Location, l.Label, l.Detail, Replace(field, l.Value), Executes: true))],
                SearchField.After or SearchField.Before => [.. Dates(value).Select(d => new SearchSuggestion(SearchSuggestionKind.Date, d.Label, d.Value, Replace(field, d.Value), Executes: true))],
                SearchField.Is => [.. StateValues(States, value, "Token.Is.").Select(s => new SearchSuggestion(SearchSuggestionKind.State, s.Label, Term(field, s.Value).ToQueryText(), Replace(field, s.Value), Executes: true))],
                SearchField.Has => [.. StateValues(["attachment"], value, "Token.Has.").Select(s => new SearchSuggestion(SearchSuggestionKind.State, s.Label, Term(field, s.Value).ToQueryText(), Replace(field, s.Value), Executes: true))],
                _ => [],
            };
        }

        List<SearchSuggestion> suggestions = [];
        if (colon < 0)
        {
            foreach (string name in SearchFieldNames.All.Where(n => n.StartsWith(body, StringComparison.OrdinalIgnoreCase)))
            {
                if (SearchFieldNames.TryParse(name, out SearchField named))
                {
                    suggestions.Add(new SearchSuggestion(SearchSuggestionKind.FieldName, name + ":", SearchLabels.FieldName(named), prefix + negation + name + ":", Executes: false));
                }
            }
        }

        // 自由文字兩個字元以上：符合的聯絡人，採用時以位址當作文字搜尋（寄件者、收件者都會比對）
        if (negation.Length == 0 && body.Length >= 2 && !body.StartsWith('"'))
        {
            foreach ((string label, string? detail, string address) in await ContactsAsync(body, scope, directory, cancellationToken).ConfigureAwait(false))
            {
                suggestions.Add(new SearchSuggestion(SearchSuggestionKind.Contact, label, detail, prefix + Term(SearchField.Text, address).ToQueryText() + " ", Executes: true));
            }
        }

        return [.. suggestions.Take(MaxSuggestions)];
    }

    /// <summary>文字結尾正在輸入的詞從哪裡開始：最後一個不在引號中的空白或括號之後。</summary>
    public static int CurrentWordStart(string text)
    {
        int start = 0;
        bool quoted = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '"' && (!quoted || text[i - 1] != '\\'))
            {
                quoted = !quoted;
            }
            else if (!quoted && (char.IsWhiteSpace(c) || c is '(' or ')'))
            {
                start = i + 1;
            }
        }

        return start;
    }

    /// <summary>以值建立詞項：可以不加引號寫回查詢文字時是一般的值，否則是片語。</summary>
    private static SearchTerm Term(SearchField field, string value)
    {
        try
        {
            return new SearchTerm(field, value);
        }
        catch (ArgumentException)
        {
            return new SearchTerm(field, value, isPhrase: true);
        }
    }

    private async Task<IReadOnlyList<SearchSuggestion>> EmptyAsync(MailboxDirectory? directory, CancellationToken cancellationToken)
    {
        List<SearchSuggestion> suggestions = [];
        if (_recents is not null)
        {
            IReadOnlyList<RecentSearch> recent = await _recents.ListAsync(cancellationToken).ConfigureAwait(false);
            foreach (RecentSearch search in recent.Take(MaxRecentSuggestions))
            {
                suggestions.Add(new SearchSuggestion(SearchSuggestionKind.RecentSearch, search.QueryText, SearchScopes.Describe(search.Scope, directory), search.QueryText, Executes: true)
                {
                    Scope = search.Scope,
                });
            }

            if (recent.Count > 0)
            {
                suggestions.Add(new SearchSuggestion(SearchSuggestionKind.ClearRecentSearches, SearchStrings.Table["Suggest.ClearRecent"], null, string.Empty, Executes: false));
            }
        }

        foreach (string hint in OperatorHints.Take(MaxSuggestions - suggestions.Count))
        {
            bool complete = !hint.EndsWith(':');
            suggestions.Add(new SearchSuggestion(SearchSuggestionKind.Operator, hint, HintDetail(hint), complete ? hint + " " : hint, complete));
        }

        return suggestions;
    }

    private static string HintDetail(string hint) => hint switch
    {
        "has:attachment" => SearchStrings.Table["Token.Has.attachment"],
        "is:unread" => SearchStrings.Table["Token.Is.unread"],
        _ => SearchFieldNames.TryParse(hint.TrimEnd(':'), out SearchField field) ? SearchLabels.FieldName(field) : hint,
    };

    private async Task<IReadOnlyList<(string Label, string? Detail, string Address)>> ContactsAsync(
        string query, MailboxView scope, MailboxDirectory? directory, CancellationToken cancellationToken)
    {
        if (_contacts is null)
        {
            return [];
        }

        IReadOnlyList<AccountId> accounts = scope.Account is { } account
            ? [account]
            : [.. (directory?.Accounts ?? []).Select(a => a.Account.Id)];
        IReadOnlyList<RecipientSuggestion> found = await _contacts.FindAsync(accounts, query, MaxSuggestions, cancellationToken).ConfigureAwait(false);
        return [.. found.Select(c => string.IsNullOrWhiteSpace(c.DisplayName) ? (c.Address, (string?)null, c.Address) : (c.DisplayName, c.Address, c.Address))];
    }

    /// <summary>資料夾與標籤，依資料夾窗格的順序：跨帳號的檢視，再依帳號的資料夾樹。有角色的以英文的角色名稱作為值，同一個值只出現一次。</summary>
    private static IEnumerable<(string Label, string? Detail, string Value)> Locations(MailboxDirectory? directory, string typed)
    {
        if (directory is null)
        {
            return [];
        }

        List<(string Label, string? Detail, string Value)> all =
        [
            (MailboxStrings.Table["FolderInbox"], null, "inbox"),
            (MailboxStrings.Table["NavStarred"], null, "starred"),
            (MailboxStrings.Table["NavDrafts"], null, "drafts"),
            (MailboxStrings.Table["NavSent"], null, "sent"),
            (MailboxStrings.Table["NavAllMail"], null, "all"),
        ];
        foreach (AccountFolders entry in directory.Accounts)
        {
            string account = SearchScopes.AccountName(entry.Account.Id, directory);
            foreach (MailFolder folder in SearchScopes.Flatten(entry.Folders))
            {
                string? role = folder.Role switch
                {
                    FolderRole.Inbox => "inbox",
                    FolderRole.Sent => "sent",
                    FolderRole.Drafts => "drafts",
                    FolderRole.Archive => "archive",
                    FolderRole.Trash => "trash",
                    FolderRole.Junk => "spam",
                    _ => null,
                };
                all.Add((FolderNodeViewModel.DisplayName(folder), role is null ? account : null, role ?? folder.Name));
            }
        }

        return all
            .DistinctBy(l => l.Value, StringComparer.OrdinalIgnoreCase)
            .Where(l => typed.Length == 0
                || l.Label.Contains(typed, StringComparison.CurrentCultureIgnoreCase)
                || l.Value.Contains(typed, StringComparison.OrdinalIgnoreCase))
            .Take(MaxSuggestions);
    }

    /// <summary>今天、昨天與幾個相對的日期（以 <c>YYYY-MM-DD</c> 寫成，<c>after:</c> 與 <c>before:</c> 都接受）。</summary>
    private IEnumerable<(string Label, string Value)> Dates(string typed)
    {
        DateTime today = TimeZoneInfo.ConvertTime(_time.GetUtcNow(), _time.LocalTimeZone).Date;
        static string Day(DateTime date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        (string Label, string Value)[] dates =
        [
            (SearchStrings.Table["Suggest.Today"], "today"),
            (SearchStrings.Table["Suggest.Yesterday"], "yesterday"),
            (SearchStrings.Table.Format("Suggest.DaysAgo", 7), Day(today.AddDays(-7))),
            (SearchStrings.Table.Format("Suggest.DaysAgo", 30), Day(today.AddDays(-30))),
            (SearchStrings.Table["Suggest.YearAgo"], Day(today.AddYears(-1))),
        ];
        return dates.Where(d => typed.Length == 0
            || d.Value.StartsWith(typed, StringComparison.OrdinalIgnoreCase)
            || d.Label.Contains(typed, StringComparison.CurrentCultureIgnoreCase));
    }

    private static IEnumerable<(string Label, string Value)> StateValues(IEnumerable<string> values, string typed, string keyPrefix) =>
        values.Where(v => v.StartsWith(typed, StringComparison.OrdinalIgnoreCase)).Select(v => (SearchStrings.Table[keyPrefix + v], v));
}
