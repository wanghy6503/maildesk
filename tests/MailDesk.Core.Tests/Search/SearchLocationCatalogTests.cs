using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;

namespace MailDesk.Core.Tests.Search;

public sealed class SearchLocationCatalogTests
{
    private static readonly AccountId A = new(1);
    private static readonly AccountId B = new(2);

    private static readonly SearchLocation InboxA = Location(10, A, SearchLocationRole.Inbox, "INBOX", "收件匣");
    private static readonly SearchLocation WorkA = Location(11, A, null, "Work", "Work");
    private static readonly SearchLocation AlphaA = Location(12, A, null, "Projects/Alpha", "Alpha");
    private static readonly SearchLocation TrashA = Location(13, A, SearchLocationRole.Trash, "Deleted Items", "垃圾桶");
    private static readonly SearchLocation StarredA = new(new FolderId(14), A, SearchLocationKind.View, SearchLocationRole.Starred, "starred", "星號");
    private static readonly SearchLocation InboxB = Location(20, B, SearchLocationRole.Inbox, "INBOX", "收件匣");
    private static readonly SearchLocation WorkB = Location(21, B, null, "work", "work");
    private static readonly SearchLocation ArchiveFolderB = Location(22, B, null, "Archive", "Archive");

    private static readonly SearchLocationCatalog Catalog = new(
        [InboxA, WorkA, AlphaA, TrashA, StarredA, InboxB, WorkB, ArchiveFolderB],
        [
            new KeyValuePair<string, SearchLocationRole>("收件匣", SearchLocationRole.Inbox),
            new KeyValuePair<string, SearchLocationRole>("垃圾桶", SearchLocationRole.Trash),
            new KeyValuePair<string, SearchLocationRole>("星號", SearchLocationRole.Starred),
        ]);

    [Theory]
    [InlineData("inbox", new long[] { 10, 20 })]
    [InlineData("INBOX", new long[] { 10, 20 })]
    [InlineData("收件匣", new long[] { 10, 20 })]
    [InlineData(" trash ", new long[] { 13 })]
    [InlineData("垃圾桶", new long[] { 13 })]
    [InlineData("starred", new long[] { 14 })]
    [InlineData("星號", new long[] { 14 })]
    // 角色名稱優先於路徑：沒有角色的同名資料夾不算
    [InlineData("work", new long[] { 11, 21 })]
    [InlineData("Projects/Alpha", new long[] { 12 })]
    [InlineData("alpha", new long[] { 12 })]
    [InlineData("Deleted Items", new long[] { 13 })]
    // 角色名稱沒有任何集合時，繼續以路徑與顯示名稱比對
    [InlineData("archive", new long[] { 22 })]
    [InlineData("spam", new long[0])]
    [InlineData("nowhere", new long[0])]
    [InlineData("  ", new long[0])]
    public void Values_match_role_names_then_full_paths_then_display_names(string value, long[] expected) =>
        Assert.Equal(expected, Catalog.Resolve(value).Select(l => l.Id.Value));

    [Fact]
    public void Role_names_include_the_canonical_english_names_and_the_given_localized_ones()
    {
        Assert.Equal(
            new[] { "inbox", "sent", "drafts", "archive", "trash", "spam", "starred", "all" }.Order(StringComparer.Ordinal),
            SearchLocationCatalog.CanonicalRoleNames.Order(StringComparer.Ordinal));
        Assert.True(Catalog.TryGetRole("All", out SearchLocationRole all));
        Assert.Equal(SearchLocationRole.All, all);
        Assert.True(Catalog.TryGetRole("收件匣", out SearchLocationRole inbox));
        Assert.Equal(SearchLocationRole.Inbox, inbox);
        Assert.False(new SearchLocationCatalog([]).TryGetRole("收件匣", out _));
    }

    private static SearchLocation Location(long id, AccountId account, SearchLocationRole? role, string path, string displayName) =>
        new(new FolderId(id), account, SearchLocationKind.Folder, role, path, displayName);
}
