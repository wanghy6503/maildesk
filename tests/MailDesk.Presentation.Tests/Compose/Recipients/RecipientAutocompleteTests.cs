using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Recipients;
using MailDesk.Presentation.Compose.Recipients;
using static MailDesk.Presentation.Tests.Compose.Recipients.Recipients;

namespace MailDesk.Presentation.Tests.Compose.Recipients;

public sealed class RecipientAutocompleteTests
{
    [Theory]
    [InlineData("m", false)]
    [InlineData(" m ", false)]
    [InlineData("mi", true)]
    [InlineData("王", true)]
    [InlineData("あ", true)]
    [InlineData("한", true)]
    [InlineData("", false)]
    public void Suggestions_are_looked_up_after_two_characters_or_one_cjk_character(string text, bool expected)
    {
        Assert.Equal(expected, RecipientAutocompleteViewModel.ShouldQuery(text));
    }

    [Fact]
    public void Typing_queries_the_draft_accounts_once_the_text_is_long_enough()
    {
        var suggestions = new FakeSuggestions { Immediate = _ => [] };
        var fields = Fields(suggestions);
        fields.SuggestionAccounts = [Work, Personal];

        Type(fields.To, "mi");

        FakeSuggestions.Query query = Assert.Single(suggestions.Queries);
        Assert.Equal("mi", query.Text);
        Assert.Equal([Work, Personal], query.Accounts);
    }

    [Fact]
    public void Without_any_account_nothing_is_looked_up()
    {
        var suggestions = new FakeSuggestions { Immediate = _ => [] };
        var fields = Fields(suggestions);
        fields.SuggestionAccounts = [];

        Type(fields.To, "ming");

        Assert.Empty(suggestions.Queries);
        Assert.False(fields.To.Suggestions.IsOpen);
    }

    [Fact]
    public void The_list_keeps_the_ranking_shows_at_most_eight_and_excludes_addresses_already_in_the_draft()
    {
        RecipientSuggestion[] ranked = [.. Enumerable.Range(1, 12).Select(i => Suggestion($"m{i}@example.com", score: 100 - i))];
        var suggestions = new FakeSuggestions { Immediate = _ => ranked };
        var fields = Fields(suggestions);
        fields.SetAddresses(new DraftAddresses([Address("M1@example.com")], [], [Address("m3@example.com")]));

        Type(fields.Cc, "m@");

        Assert.True(fields.Cc.Suggestions.IsOpen);
        Assert.Equal(
            ["m2@example.com", "m4@example.com", "m5@example.com", "m6@example.com", "m7@example.com", "m8@example.com", "m9@example.com", "m10@example.com"],
            fields.Cc.Suggestions.Items.Select(item => item.Address));
        Assert.Equal(RecipientAutocompleteViewModel.MaxItems + 2, suggestions.Queries[^1].Limit);
        Assert.Equal(-1, fields.Cc.Suggestions.SelectedIndex);
    }

    [Fact]
    public void Arrow_keys_select_a_suggestion_and_enter_adopts_it_with_its_name()
    {
        var suggestions = new FakeSuggestions { Immediate = _ => [Suggestion("ming@example.com", "Wang Ming"), Suggestion("mia@example.com")] };
        var fields = Fields(suggestions);
        Type(fields.To, "mi");

        Assert.True(fields.To.HandleKey(RecipientKey.Down, shift: false, caretAtStart: false));
        Assert.True(fields.To.HandleKey(RecipientKey.Down, shift: false, caretAtStart: false));
        Assert.True(fields.To.HandleKey(RecipientKey.Up, shift: false, caretAtStart: false));
        Assert.Equal("ming@example.com", fields.To.Suggestions.Selected?.Address);

        Assert.True(fields.To.HandleKey(RecipientKey.Enter, shift: false, caretAtStart: false));

        RecipientToken token = Assert.Single(fields.To.Tokens);
        Assert.Equal("Wang Ming", token.DisplayName);
        Assert.Equal("ming@example.com", token.Address);
        Assert.Equal(string.Empty, fields.To.InputText);
        Assert.False(fields.To.Suggestions.IsOpen);
    }

    [Fact]
    public void Tab_adopts_the_selected_suggestion_and_keeps_the_focus_in_the_field()
    {
        var suggestions = new FakeSuggestions { Immediate = _ => [Suggestion("ming@example.com", "Wang Ming")] };
        var fields = Fields(suggestions);
        Type(fields.To, "wa");
        fields.To.HandleKey(RecipientKey.Down, shift: false, caretAtStart: false);

        Assert.True(fields.To.HandleKey(RecipientKey.Tab, shift: false, caretAtStart: false));
        Assert.Equal(["Wang Ming"], Shown(fields.To));
    }

    [Fact]
    public void Enter_without_a_selected_suggestion_uses_the_typed_text()
    {
        var suggestions = new FakeSuggestions { Immediate = _ => [Suggestion("ming@example.org", "Wang Ming")] };
        var fields = Fields(suggestions);
        Type(fields.To, "ming@example.com");

        fields.To.HandleKey(RecipientKey.Enter, shift: false, caretAtStart: false);

        Assert.Equal(["ming@example.com"], Addresses(fields.To));
    }

    [Fact]
    public void Losing_the_focus_with_a_selected_suggestion_adopts_it()
    {
        var suggestions = new FakeSuggestions { Immediate = _ => [Suggestion("ming@example.com", "Wang Ming")] };
        var fields = Fields(suggestions);
        Type(fields.To, "wa");
        fields.To.HandleKey(RecipientKey.Down, shift: false, caretAtStart: false);

        fields.To.CommitInput();

        Assert.Equal(["Wang Ming"], Shown(fields.To));
    }

    [Fact]
    public void Escape_closes_the_list_and_keeps_the_text()
    {
        var suggestions = new FakeSuggestions { Immediate = _ => [Suggestion("ming@example.com")] };
        var fields = Fields(suggestions);
        Type(fields.To, "mi");
        Assert.True(fields.HasOpenSuggestions);

        Assert.True(fields.To.HandleKey(RecipientKey.Escape, shift: false, caretAtStart: false));

        Assert.False(fields.To.Suggestions.IsOpen);
        Assert.False(fields.HasOpenSuggestions);
        Assert.Equal("mi", fields.To.InputText);
        Assert.False(fields.To.HandleKey(RecipientKey.Down, shift: false, caretAtStart: false));
    }

    [Fact]
    public void Deleting_the_text_below_the_threshold_closes_the_list()
    {
        var suggestions = new FakeSuggestions { Immediate = _ => [Suggestion("ming@example.com")] };
        var fields = Fields(suggestions);
        Type(fields.To, "mi");

        fields.To.InputText = "m";

        Assert.False(fields.To.Suggestions.IsOpen);
        Assert.Empty(fields.To.Suggestions.Items);
    }

    [Fact]
    public async Task A_late_result_of_an_older_query_does_not_replace_the_newer_one()
    {
        var suggestions = new FakeSuggestions();
        var fields = Fields(suggestions);
        Type(fields.To, "mi");
        Task older = fields.To.Suggestions.CurrentQuery;
        Type(fields.To, "n");
        Task newer = fields.To.Suggestions.CurrentQuery;

        suggestions.Complete(1, Suggestion("min@example.com"));
        await newer;
        suggestions.Complete(0, Suggestion("mia@example.com"), Suggestion("mike@example.com"));
        await older;

        Assert.Equal(["min@example.com"], fields.To.Suggestions.Items.Select(item => item.Address));
        Assert.Equal(["mi", "min"], suggestions.Queries.Select(query => query.Text));
    }

    [Fact]
    public async Task A_result_that_arrives_after_the_list_was_closed_is_dropped()
    {
        var suggestions = new FakeSuggestions();
        var fields = Fields(suggestions);
        Type(fields.To, "mi");
        Task pending = fields.To.Suggestions.CurrentQuery;

        fields.To.CommitInput();
        suggestions.Complete(0, Suggestion("mia@example.com"));
        await pending;

        Assert.False(fields.To.Suggestions.IsOpen);
        Assert.Empty(fields.To.Suggestions.Items);
    }

    [Fact]
    public async Task A_failed_lookup_only_hides_the_list_and_is_reported()
    {
        List<Exception> failures = [];
        var fields = new RecipientFieldsViewModel(new FailingSuggestions(), failures.Add) { SuggestionAccounts = [Work] };

        Type(fields.To, "mi");
        await fields.To.Suggestions.CurrentQuery;

        Assert.False(fields.To.Suggestions.IsOpen);
        Assert.IsType<InvalidOperationException>(Assert.Single(failures));
        Assert.Equal("mi", fields.To.InputText);
    }

    [Fact]
    public void Suggestion_items_read_their_name_and_address()
    {
        using (Mailbox.CultureScope.English())
        {
            var named = new RecipientSuggestionItem("Wang Ming", "ming@example.com");
            var bare = new RecipientSuggestionItem(null, "ming@example.com");

            Assert.Equal(("Wang Ming", "ming@example.com", "Wang Ming, ming@example.com"), (named.ShownText, named.Detail, named.AutomationName));
            Assert.Equal(("ming@example.com", null, "ming@example.com"), (bare.ShownText, bare.Detail, bare.AutomationName));
        }
    }

    private sealed class FailingSuggestions : IRecipientSuggestions
    {
        public Task<IReadOnlyList<RecipientSuggestion>> FindAsync(IReadOnlyList<Core.Mailbox.AccountId> accounts, string query, int limit, CancellationToken cancellationToken = default) =>
            Task.FromException<IReadOnlyList<RecipientSuggestion>>(new InvalidOperationException("The history could not be read."));
    }
}
