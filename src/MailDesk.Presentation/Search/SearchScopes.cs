using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Mailbox;

namespace MailDesk.Presentation.Search;

/// <summary>
/// 搜尋範圍（檢視描述去掉搜尋文字）的名稱、chip、擴大與是否仍然存在。名稱取自導覽的快照；
/// 快照還沒讀到或已不包含範圍中的帳號與資料夾時，以「已不存在的帳號」與「已不存在的資料夾」顯示。
/// </summary>
public static class SearchScopes
{
    /// <summary>
    /// 檢視去掉搜尋文字後的範圍；篩選與是否包含垃圾桶與垃圾郵件保留。「稍後處理」與「提醒」不是集合，
    /// 從它們開始的搜尋以同一個帳號範圍的所有郵件為範圍（結果中稍後處理中的討論串仍有標示）。
    /// </summary>
    public static MailboxView Of(MailboxView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        return view.Kind is MailboxViewKind.Snoozed or MailboxViewKind.Reminders
            ? Rescope(view with { SearchText = string.Empty }, new MailboxView(MailboxViewKind.AllMail, view.Account))
            : view with { SearchText = string.Empty };
    }

    /// <summary>
    /// 範圍的 chip，依顯示順序：位置、帳號、包含垃圾桶與垃圾郵件、篩選。位置在範圍已經是所有郵件時不能移除；
    /// 帳號只在範圍是單一帳號時出現。
    /// </summary>
    public static IReadOnlyList<SearchChip> Chips(MailboxView scope, MailboxDirectory? directory)
    {
        ArgumentNullException.ThrowIfNull(scope);
        List<SearchChip> chips = [new(SearchChipKind.Location, LocationName(scope, directory), isRemovable: scope.Kind != MailboxViewKind.AllMail)];
        if (scope.Account is { } account)
        {
            chips.Add(new SearchChip(SearchChipKind.Account, AccountName(account, directory)));
        }

        if (scope.SearchIncludesTrashAndSpam)
        {
            chips.Add(new SearchChip(SearchChipKind.TrashAndSpam, SearchStrings.Table["Scope.TrashAndSpam"]));
        }

        if (scope.Filter != ThreadFilter.All)
        {
            chips.Add(new SearchChip(SearchChipKind.Filter, FilterName(scope.Filter)));
        }

        return chips;
    }

    /// <summary>
    /// 移除一個範圍的 chip 之後的檢視：位置改為同一帳號的所有郵件、帳號改為所有帳號的所有郵件、
    /// 不再包含垃圾桶與垃圾郵件、篩選改為全部。搜尋文字與其他欄位保留。
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="kind"/> 是 <see cref="SearchChipKind.Condition"/>。</exception>
    public static MailboxView Without(MailboxView view, SearchChipKind kind)
    {
        ArgumentNullException.ThrowIfNull(view);
        return kind switch
        {
            SearchChipKind.Location => Rescope(view, new MailboxView(MailboxViewKind.AllMail, view.Account)),
            SearchChipKind.Account => Rescope(view, new MailboxView(MailboxViewKind.AllMail)),
            SearchChipKind.TrashAndSpam => view with { SearchIncludesTrashAndSpam = false },
            SearchChipKind.Filter => view with { Filter = ThreadFilter.All },
            _ => throw new ArgumentException("Conditions are removed from the query, not from the scope.", nameof(kind)),
        };
    }

    /// <summary>範圍中的帳號與資料夾或標籤都還存在。</summary>
    public static bool Exists(MailboxView scope, MailboxDirectory directory)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(directory);
        if (scope.Account is not { } account)
        {
            return true;
        }

        AccountFolders? entry = directory.Accounts.FirstOrDefault(a => a.Account.Id == account);
        return entry is not null && (scope.Folder is not { } folder || Find(entry.Folders, folder) is not null);
    }

    /// <summary>一行的範圍說明，例如「收件匣．青嶼科技」「所有帳號的收件匣．未讀」。</summary>
    public static string Describe(MailboxView scope, MailboxDirectory? directory)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return Chips(scope, directory)
            .Select(chip => chip.Label)
            .Aggregate((left, right) => SearchStrings.Table.Format("Scope.Join", left, right));
    }

    /// <summary>範圍本身是垃圾桶或垃圾郵件的資料夾（這時不需要「也搜尋垃圾桶與垃圾郵件」）。</summary>
    public static bool IsTrashOrSpam(MailboxView scope, MailboxDirectory? directory) =>
        FolderOf(scope, directory)?.Role is FolderRole.Trash or FolderRole.Junk;

    internal static string AccountName(AccountId account, MailboxDirectory? directory) =>
        directory?.Accounts.FirstOrDefault(a => a.Account.Id == account)?.Account is { } found
            ? string.IsNullOrWhiteSpace(found.Name) ? found.Address : found.Name
            : SearchStrings.Table["Scope.MissingAccount"];

    internal static IEnumerable<MailFolder> Flatten(IEnumerable<MailFolder> folders) =>
        folders.SelectMany(folder => Flatten(folder.Children).Prepend(folder));

    private static MailboxView Rescope(MailboxView view, MailboxView scope) => scope with
    {
        Filter = view.Filter,
        SearchText = view.SearchText,
        SearchIncludesTrashAndSpam = view.SearchIncludesTrashAndSpam,
    };

    private static string LocationName(MailboxView scope, MailboxDirectory? directory)
    {
        string? kindName = scope.Kind switch
        {
            MailboxViewKind.UnifiedInbox => MailboxStrings.Table["FolderInbox"],
            MailboxViewKind.Starred => MailboxStrings.Table["NavStarred"],
            MailboxViewKind.Drafts => MailboxStrings.Table["NavDrafts"],
            MailboxViewKind.Sent => MailboxStrings.Table["NavSent"],
            _ => null,
        };

        if (scope.Kind == MailboxViewKind.AllMail)
        {
            return SearchStrings.Table["Scope.AllMail"];
        }

        if (kindName is not null)
        {
            return scope.Account is null ? SearchStrings.Table.Format("Scope.AllAccounts", kindName) : kindName;
        }

        return FolderOf(scope, directory) is { } folder
            ? FolderNodeViewModel.DisplayName(folder)
            : SearchStrings.Table["Scope.MissingFolder"];
    }

    private static string FilterName(ThreadFilter filter) => SearchStrings.Table[filter switch
    {
        ThreadFilter.Unread => "Filter.Unread",
        ThreadFilter.Starred => "Filter.Starred",
        _ => "Filter.HasAttachments",
    }];

    private static MailFolder? FolderOf(MailboxView scope, MailboxDirectory? directory) =>
        scope.Folder is { } folder && scope.Account is { } account
            && directory?.Accounts.FirstOrDefault(a => a.Account.Id == account) is { } entry
            ? Find(entry.Folders, folder)
            : null;

    private static MailFolder? Find(IEnumerable<MailFolder> folders, FolderId id) => Flatten(folders).FirstOrDefault(f => f.Id == id);
}
