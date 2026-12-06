using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Tests.Mailbox;

public sealed class MailboxViewTests
{
    private static readonly AccountId Work = new(1);
    private static readonly FolderId Projects = new(10);

    [Fact]
    public void Views_with_identical_fields_are_the_same_view()
    {
        var first = new MailboxView(MailboxViewKind.Folder, Work, Projects) { Filter = ThreadFilter.Unread, SearchText = "報價" };
        var second = new MailboxView(MailboxViewKind.Folder, Work, Projects) { Filter = ThreadFilter.Unread, SearchText = "報價" };

        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
    }

    public static TheoryData<MailboxView> DifferentViews() =>
    [
        new MailboxView(MailboxViewKind.Label, Work, Projects) { Filter = ThreadFilter.Unread, SearchText = "報價" },
        new MailboxView(MailboxViewKind.Folder, new AccountId(2), Projects) { Filter = ThreadFilter.Unread, SearchText = "報價" },
        new MailboxView(MailboxViewKind.Folder, Work, new FolderId(11)) { Filter = ThreadFilter.Unread, SearchText = "報價" },
        new MailboxView(MailboxViewKind.Folder, Work, Projects) { Filter = ThreadFilter.Starred, SearchText = "報價" },
        new MailboxView(MailboxViewKind.Folder, Work, Projects) { Filter = ThreadFilter.Unread, SearchText = "合約" },
    ];

    [Theory]
    [MemberData(nameof(DifferentViews))]
    public void Views_that_differ_in_any_field_are_different_views(MailboxView other)
    {
        var view = new MailboxView(MailboxViewKind.Folder, Work, Projects) { Filter = ThreadFilter.Unread, SearchText = "報價" };

        Assert.NotEqual(view, other);
    }

    [Fact]
    public void Account_scope_distinguishes_all_accounts_from_a_single_account()
    {
        Assert.NotEqual(new MailboxView(MailboxViewKind.Starred), new MailboxView(MailboxViewKind.Starred, Work));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Blank_search_text_means_the_view_is_not_a_search(string text)
    {
        var view = new MailboxView(MailboxViewKind.UnifiedInbox) { SearchText = text };

        Assert.False(view.IsSearch);
        Assert.Equal(new MailboxView(MailboxViewKind.UnifiedInbox), view);
    }

    [Fact]
    public void Search_text_ignores_surrounding_whitespace()
    {
        var view = new MailboxView(MailboxViewKind.UnifiedInbox) { SearchText = "  invoice " };

        Assert.True(view.IsSearch);
        Assert.Equal(new MailboxView(MailboxViewKind.UnifiedInbox) { SearchText = "invoice" }, view);
    }

    [Theory]
    [InlineData(MailboxViewKind.Folder)]
    [InlineData(MailboxViewKind.Label)]
    public void Folder_and_label_views_require_an_account_and_a_folder(MailboxViewKind kind)
    {
        Assert.Throws<ArgumentException>(() => new MailboxView(kind, Work));
        Assert.Throws<ArgumentException>(() => new MailboxView(kind, null, Projects));
    }

    [Theory]
    [InlineData(MailboxViewKind.UnifiedInbox)]
    [InlineData(MailboxViewKind.Starred)]
    [InlineData(MailboxViewKind.Drafts)]
    [InlineData(MailboxViewKind.Sent)]
    [InlineData(MailboxViewKind.AllMail)]
    public void Other_views_cannot_name_a_folder(MailboxViewKind kind)
    {
        Assert.Throws<ArgumentException>(() => new MailboxView(kind, Work, Projects));
    }

    [Fact]
    public void Filter_and_search_can_change_while_the_location_stays()
    {
        var inbox = new MailboxView(MailboxViewKind.Folder, Work, Projects);

        MailboxView unread = inbox with { Filter = ThreadFilter.Unread };

        Assert.Equal(MailboxViewKind.Folder, unread.Kind);
        Assert.Equal(Work, unread.Account);
        Assert.Equal(Projects, unread.Folder);
        Assert.NotEqual(inbox, unread);
    }

    [Fact]
    public void Searching_trash_and_spam_too_is_a_different_search_view()
    {
        var search = new MailboxView(MailboxViewKind.Folder, Work, Projects) { SearchText = "報價" };

        MailboxView expanded = search with { SearchIncludesTrashAndSpam = true };

        Assert.False(search.SearchIncludesTrashAndSpam);
        Assert.NotEqual(search, expanded);
        Assert.Equal(expanded, search with { SearchIncludesTrashAndSpam = true });
    }

    [Theory]
    [InlineData(0)]
    [InlineData(9)]
    public void Account_identity_color_must_be_between_one_and_eight(int color)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new Account(Work, "Work", "work@example.com", color));
    }
}
