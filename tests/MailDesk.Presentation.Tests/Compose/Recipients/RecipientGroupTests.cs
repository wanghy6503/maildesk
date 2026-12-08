using MailDesk.Core.Compose;
using MailDesk.Core.Contacts;
using MailDesk.Presentation.Compose.Recipients;
using MailDesk.Presentation.Tests.Mailbox;
using static MailDesk.Presentation.Tests.Compose.Recipients.Recipients;

namespace MailDesk.Presentation.Tests.Compose.Recipients;

/// <summary>收件者欄位的群組：候選的最後列出符合的群組，選擇時展開為成員的主要位址，整組以一個動作加入，可以一次復原。</summary>
public sealed class RecipientGroupTests : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();
    private readonly FakeGroupDirectory _groups = new();

    [Fact]
    public async Task Matching_groups_are_listed_after_the_people_with_their_member_count()
    {
        var suggestions = new FakeSuggestions { Immediate = _ => [Suggestion("fan@example.com", "范")] };
        RecipientFieldsViewModel fields = Fields(suggestions);
        fields.Groups = _groups;
        _groups.Groups.Add(new ContactGroupSuggestion(new ContactGroupId(5), AddressBookId.ThisComputer, "家人", 3));

        Type(fields.To, "家");
        await fields.To.Suggestions.CurrentQuery;

        Assert.Equal([("家", RecipientAutocompleteViewModel.MaxGroups)], _groups.Queries);
        Assert.Equal(["范", "家人"], fields.To.Suggestions.Items.Select(item => item.ShownText));
        RecipientSuggestionItem group = fields.To.Suggestions.Items[^1];
        Assert.True(group.IsGroup);
        Assert.Equal("群組 · 3 位成員", group.Address);
        Assert.Equal("群組「家人」，3 位成員", group.AutomationName);
        Assert.False(fields.To.Suggestions.Items[0].IsGroup);
    }

    [Fact]
    public async Task Choosing_a_group_adds_its_members_in_one_change_and_one_undo_restores_every_field()
    {
        RecipientFieldsViewModel fields = Fields(new FakeSuggestions { Immediate = _ => [] });
        fields.Groups = _groups;
        fields.SetAddresses(new DraftAddresses([Address("boss@example.com")], [Address("mom@example.com", "媽媽")], []));
        _groups.Members[new ContactGroupId(5)] = [new ContactGroupRecipient("mom@example.com", "媽媽"), new ContactGroupRecipient("dad@example.com", "爸爸")];
        List<RecipientsChangedEventArgs> changes = [];
        List<RecipientGroupAddedEventArgs> added = [];
        fields.Changed += (_, e) => changes.Add(e);
        fields.GroupAdded += (_, e) => added.Add(e);

        fields.To.AdoptSuggestion(new RecipientSuggestionItem("家人", "群組 · 2 位成員") { Group = new ContactGroupSuggestion(new ContactGroupId(5), AddressBookId.ThisComputer, "家人", 2) });
        await fields.To.CurrentExpansion;

        Assert.Equal(["boss@example.com", "mom@example.com", "dad@example.com"], Addresses(fields.To));
        Assert.Empty(fields.Cc.Tokens);
        Assert.Single(changes, change => change.Field == RecipientFieldKind.To);
        Assert.All(changes, change => Assert.Equal(RecipientChangeSource.User, change.Source));
        RecipientGroupAddedEventArgs group = Assert.Single(added);
        Assert.Equal(("家人", 2), (group.GroupName, group.Count));

        Assert.True(group.Undo());
        Assert.Equal(["boss@example.com"], Addresses(fields.To));
        Assert.Equal(["mom@example.com"], Addresses(fields.Cc));
        Assert.Equal("媽媽", fields.Cc.Tokens[0].DisplayName);
    }

    [Fact]
    public async Task Undo_does_nothing_once_the_recipients_changed_again()
    {
        RecipientFieldsViewModel fields = Fields(new FakeSuggestions { Immediate = _ => [] });
        fields.Groups = _groups;
        _groups.Members[new ContactGroupId(5)] = [new ContactGroupRecipient("dad@example.com", null)];
        RecipientGroupAddedEventArgs? added = null;
        fields.GroupAdded += (_, e) => added = e;

        fields.To.AdoptSuggestion(new RecipientSuggestionItem("家人", "群組 · 1 位成員") { Group = new ContactGroupSuggestion(new ContactGroupId(5), AddressBookId.ThisComputer, "家人", 1) });
        await fields.To.CurrentExpansion;
        fields.Cc.Add([Address("later@example.com")], RecipientChangeSource.User);

        Assert.False(added!.Undo());
        Assert.Equal(["dad@example.com"], Addresses(fields.To));
        Assert.Equal(["later@example.com"], Addresses(fields.Cc));
    }

    public void Dispose() => _culture.Dispose();

    /// <summary>群組的替身：候選與成員由測試指定，查詢記下來。</summary>
    private sealed class FakeGroupDirectory : IContactGroupDirectory
    {
        public List<ContactGroupSuggestion> Groups { get; } = [];

        public Dictionary<ContactGroupId, IReadOnlyList<ContactGroupRecipient>> Members { get; } = [];

        public List<(string Query, int Limit)> Queries { get; } = [];

        public Task<IReadOnlyList<ContactGroupSuggestion>> FindGroupsAsync(string query, int limit, CancellationToken cancellationToken = default)
        {
            Queries.Add((query, limit));
            return Task.FromResult<IReadOnlyList<ContactGroupSuggestion>>([.. Groups.Where(group => group.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase)).Take(limit)]);
        }

        public Task<IReadOnlyList<ContactGroupRecipient>> ExpandGroupAsync(ContactGroupId group, CancellationToken cancellationToken = default) =>
            Task.FromResult(Members.GetValueOrDefault(group) ?? []);
    }
}
