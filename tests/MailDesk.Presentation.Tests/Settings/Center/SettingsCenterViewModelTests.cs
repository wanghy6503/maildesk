using System.ComponentModel;
using MailDesk.Presentation.Settings.Center;

namespace MailDesk.Presentation.Tests.Settings.Center;

/// <summary>
/// 設定中心：固定的分類、頁面的排列與建立的時機、離開的確認、深連結與不存在的頁面、搜尋與標示。
/// </summary>
public sealed class SettingsCenterViewModelTests
{
    [Fact]
    public void All_eleven_categories_are_listed_in_order_even_without_pages_and_pages_follow_their_order_then_registration()
    {
        using var center = new SettingsCenterViewModel(
        [
            Source(new FakePage("b"), SettingsCategory.General, 200),
            Source(new FakePage("a"), SettingsCategory.General, 100),
            Source(new FakePage("c"), SettingsCategory.General, 200),
            Source(new FakePage("about"), SettingsCategory.About, 100),
        ]);

        Assert.Equal(Enum.GetValues<SettingsCategory>(), center.Categories.Select(category => category.Category));
        Assert.Equal(["a", "b", "c"], center.Categories[0].Pages.Select(page => page.Id));
        Assert.Empty(center.Categories.Single(category => category.Category == SettingsCategory.AccountsAndIdentities).Pages);
        Assert.All(center.Categories, category => Assert.StartsWith("MailDesk.SettingsCenter.Category.", category.AutomationId, StringComparison.Ordinal));
        Assert.True(center.Categories[0].HasSeveralPages);
        Assert.False(center.Categories[^1].HasSeveralPages);
    }

    [Fact]
    public async Task A_page_is_created_and_loaded_once_when_first_shown_and_released_when_the_center_closes()
    {
        var first = new FakePage("first");
        var second = new FakePage("second");
        int created = 0;
        var center = new SettingsCenterViewModel(
        [
            new SettingsCenterPageSource(Descriptor("first", SettingsCategory.General, 100), _ => { created++; return first; }),
            Source(second, SettingsCategory.About, 100),
        ]);

        Assert.Equal(0, created);
        Assert.Null(center.CurrentPage);

        Assert.True(await center.ShowAsync("first"));
        Assert.True(await center.ShowAsync("second"));
        Assert.True(await center.ShowAsync("first"));

        Assert.Equal(1, created);
        Assert.Equal(1, first.Loads);
        Assert.Equal(1, second.Loads);
        Assert.Same(first, center.CurrentPage);

        center.Dispose();
        Assert.True(first.Disposed);
        Assert.True(second.Disposed);
    }

    [Fact]
    public async Task A_missing_page_opens_the_first_page_of_the_first_category_and_is_reported_without_throwing()
    {
        List<string> unknown = [];
        using var center = new SettingsCenterViewModel(
            [Source(new FakePage("about"), SettingsCategory.About, 100), Source(new FakePage("language"), SettingsCategory.General, 100)],
            reportUnknownPage: unknown.Add);

        Assert.False(await center.ShowAsync("accounts", "signIn"));

        Assert.Equal("language", center.SelectedPage?.Id);
        Assert.Equal(SettingsCategory.General, center.SelectedCategory?.Category);
        Assert.Equal(["accounts"], unknown);
        Assert.Null(center.LastHighlight);

        // 已經顯示頁面時，不存在的頁面維持原本的頁面
        await center.ShowAsync("about");
        Assert.False(await center.ShowAsync("missing"));
        Assert.Equal("about", center.SelectedPage?.Id);
    }

    [Fact]
    public async Task Opening_without_a_page_shows_the_first_page_and_a_category_without_pages_shows_no_page()
    {
        using var center = new SettingsCenterViewModel([Source(new FakePage("language"), SettingsCategory.General, 100)]);

        Assert.False(await center.ShowAsync(null));
        Assert.Equal("language", center.SelectedPage?.Id);

        SettingsCenterCategory accounts = center.Categories.Single(category => category.Category == SettingsCategory.AccountsAndIdentities);
        Assert.True(await center.SelectCategoryAsync(accounts));
        Assert.Same(accounts, center.SelectedCategory);
        Assert.Null(center.SelectedPage);
        Assert.Null(center.CurrentPage);
    }

    [Fact]
    public async Task A_page_that_refuses_to_leave_keeps_the_center_on_it_for_a_switch_a_deep_link_and_a_close()
    {
        var busy = new FakePage("backup") { MayLeave = false };
        var other = new FakePage("restore");
        using var center = new SettingsCenterViewModel(
        [
            Source(busy, SettingsCategory.DataAndMaintenance, 100),
            Source(other, SettingsCategory.DataAndMaintenance, 200),
            Source(new FakePage("about"), SettingsCategory.About, 100),
        ]);
        await center.ShowAsync("backup");
        List<string?> changes = [];
        center.PropertyChanged += (_, e) => changes.Add(e.PropertyName);

        Assert.False(await center.SelectPageAsync(center.Pages.Single(page => page.Id == "restore")));
        Assert.False(await center.SelectCategoryAsync(center.Categories[^1]));
        Assert.False(await center.ShowAsync("about", "version"));
        Assert.False(await center.ConfirmCloseAsync());

        Assert.Equal("backup", center.SelectedPage?.Id);
        Assert.Equal(SettingsCategory.DataAndMaintenance, center.SelectedCategory?.Category);
        Assert.Null(other.LoadsOrNull);
        Assert.Equal(4, busy.LeaveRequests);

        // 清單的選取要回到原本的位置
        Assert.Contains(nameof(SettingsCenterViewModel.SelectedCategory), changes);
        Assert.Contains(nameof(SettingsCenterViewModel.SelectedPage), changes);

        busy.MayLeave = true;
        Assert.True(await center.ShowAsync("restore"));
        Assert.True(await center.ConfirmCloseAsync());
    }

    [Fact]
    public async Task Closing_asks_every_created_page_and_switches_to_the_one_that_refuses()
    {
        var backup = new FakePage("backup");
        using var center = new SettingsCenterViewModel(
        [
            Source(backup, SettingsCategory.DataAndMaintenance, 100),
            Source(new FakePage("about"), SettingsCategory.About, 100),
        ]);
        await center.ShowAsync("backup");
        await center.ShowAsync("about");
        backup.MayLeave = false;

        Assert.False(await center.ConfirmCloseAsync());
        Assert.Equal("backup", center.SelectedPage?.Id);
    }

    [Fact]
    public async Task A_page_can_send_the_center_to_another_page_and_item_through_its_context()
    {
        SettingsCenterPageContext? context = null;
        var about = new FakePage("about");
        using var center = new SettingsCenterViewModel(
        [
            new SettingsCenterPageSource(Descriptor("language", SettingsCategory.General, 100), given => { context = given; return new FakePage("language"); }),
            Source(about, SettingsCategory.About, 100),
        ]);
        await center.ShowAsync("language");

        context!.ShowPage("about", "version");
        await Task.Yield();

        Assert.Equal("about", center.SelectedPage?.Id);
        Assert.Equal(new SettingsItemHighlight("about", "version"), center.LastHighlight);
        Assert.False(context.Lifetime.IsCancellationRequested);
    }

    [Theory]
    [InlineData("theme")]
    [InlineData("THEME")]
    [InlineData("ＴＨＥＭＥ")]
    [InlineData("dark mode")]
    [InlineData("colours")]
    [InlineData("  follow windows  ")]
    public void Search_matches_the_title_description_and_keywords_ignoring_case_and_full_or_half_width(string text)
    {
        using var center = SearchCenter();

        center.SearchText = text;

        SettingsSearchResult result = Assert.Single(center.SearchResults);
        Assert.Equal("appearance", result.PageId);
        Assert.Equal("theme", result.ItemId);
        Assert.True(center.IsSearching);
        Assert.False(center.IsShowingPage);
        Assert.Null(center.NoResultsText);
        Assert.Contains("Appearance page", result.Location, StringComparison.Ordinal);
        Assert.Equal("MailDesk.SettingsCenter.Result.appearance.theme", result.AutomationId);
    }

    [Fact]
    public void Every_word_of_the_search_must_match_and_no_match_explains_itself()
    {
        using var center = SearchCenter();

        center.SearchText = "theme sound";
        Assert.Empty(center.SearchResults);
        Assert.NotNull(center.NoResultsText);
        Assert.Contains("theme sound", center.NoResultsText, StringComparison.Ordinal);

        center.SearchText = "sound";
        Assert.Equal(["sound"], center.SearchResults.Select(result => result.ItemId));

        center.SearchText = "   ";
        Assert.Empty(center.SearchResults);
        Assert.False(center.IsSearching);
        Assert.Null(center.NoResultsText);
    }

    [Fact]
    public async Task Choosing_a_result_switches_to_its_page_highlights_the_item_and_clears_the_search()
    {
        using var center = SearchCenter();
        await center.ShowAsync("notifications");
        List<SettingsItemHighlight> highlights = [];
        center.HighlightRequested += (_, highlight) => highlights.Add(highlight);
        center.SearchText = "theme";

        Assert.True(await center.OpenResultAsync(center.SearchResults.Single()));

        Assert.Equal("appearance", center.SelectedPage?.Id);
        Assert.Equal(SettingsCategory.AppearanceAndLayout, center.SelectedCategory?.Category);
        Assert.Equal([new SettingsItemHighlight("appearance", "theme")], highlights);
        Assert.Equal(string.Empty, center.SearchText);
        Assert.Empty(center.SearchResults);

        // 已經在同一頁時只再標示一次
        center.SearchText = "theme";
        Assert.True(await center.OpenResultAsync(center.SearchResults.Single()));
        Assert.Equal(2, highlights.Count);
    }

    [Fact]
    public void Search_entries_are_read_again_on_every_search()
    {
        int reads = 0;
        using var center = new SettingsCenterViewModel(
        [
            new SettingsCenterPageSource(
                new SettingsCenterPageDescriptor("p", SettingsCategory.General, 1, () => "Page", () =>
                {
                    reads++;
                    return [new SettingsSearchEntry("item", "Title " + reads, "Description", [])];
                }),
                _ => new FakePage("p")),
        ]);

        center.SearchText = "title 1";
        center.SearchText = "title 2";

        Assert.Equal(2, reads);
        Assert.Equal("Title 2", Assert.Single(center.SearchResults).Title);
    }

    private static SettingsCenterViewModel SearchCenter() => new(
    [
        new SettingsCenterPageSource(
            new SettingsCenterPageDescriptor("appearance", SettingsCategory.AppearanceAndLayout, 100, () => "Appearance page", () =>
            [
                new SettingsSearchEntry("theme", "Theme", "Light, dark or follow Windows.", ["dark mode", "colours"]),
                new SettingsSearchEntry("density", "Density", "Standard or compact spacing.", []),
            ]),
            _ => new FakePage("appearance")),
        new SettingsCenterPageSource(
            new SettingsCenterPageDescriptor("notifications", SettingsCategory.NotificationsAndReminders, 100, () => "Notifications", () =>
            [
                new SettingsSearchEntry("sound", "Sound", "Play the default sound.", []),
            ]),
            _ => new FakePage("notifications")),
    ]);

    private static SettingsCenterPageDescriptor Descriptor(string id, SettingsCategory category, int order) =>
        new(id, category, order, () => "Title of " + id, () => [new SettingsSearchEntry("item", "Item of " + id, "Description of " + id, [])]);

    private static SettingsCenterPageSource Source(FakePage page, SettingsCategory category, int order) =>
        new(Descriptor(page.Id, category, order), _ => page);

    private sealed class FakePage(string id) : ISettingsCenterPage
    {
        public event PropertyChangedEventHandler? PropertyChanged
        {
            add { }
            remove { }
        }

        public string Id { get; } = id;

        public int Loads { get; private set; }

        public int? LoadsOrNull => Loads == 0 ? null : Loads;

        public bool MayLeave { get; set; } = true;

        public int LeaveRequests { get; private set; }

        public bool Disposed { get; private set; }

        public Task LoadAsync()
        {
            Loads++;
            return Task.CompletedTask;
        }

        public Task<bool> ConfirmLeaveAsync()
        {
            LeaveRequests++;
            return Task.FromResult(MayLeave);
        }

        public void Dispose() => Disposed = true;
    }
}
