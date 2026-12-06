using MailDesk.Core.Compose.Recipients;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Contacts;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Recipients;
using MailDesk.Infrastructure.Tests.Storage.Mail;
using Microsoft.Extensions.DependencyInjection;

namespace MailDesk.Infrastructure.Tests.Contacts;

/// <summary>收件者自動完成中的本機聯絡人：手動聯絡人加入候選、同等往來頻率時排在擷取項目之前，隱藏的位址不出現。</summary>
public sealed class ContactSuggestionTests
{
    private static readonly AccountId Work = new(1);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_manual_contact_ranks_before_a_harvested_address_with_the_same_frequency_and_shows_its_own_name()
    {
        var history = new FakeHistory(
            Ranked("amy.lin@example.com", "Amy Lin", sent: 1, hour: 5),
            Ranked("amy.chen@example.com", "amy", sent: 1, hour: 1));
        var contacts = new FakeContacts([new RecipientContactAddress("Amy.Chen@example.com", "Amy Chen")]);

        IReadOnlyList<RecipientSuggestion> found = await new HistoryRecipientSuggestions(history, contacts).FindAsync([Work], "amy", 8, Token);

        Assert.Equal(["amy.chen@example.com", "amy.lin@example.com"], found.Select(suggestion => suggestion.Address));
        Assert.Equal(("Amy Chen", 10L, true), (found[0].DisplayName, found[0].Score, found[0].IsContact));
        Assert.False(found[1].IsContact);
    }

    [Fact]
    public async Task A_more_frequent_harvested_address_still_ranks_before_a_manual_contact_without_history()
    {
        var history = new FakeHistory(Ranked("bob@example.com", "Bob Wang", sent: 2), Ranked("carol@example.com", "Carol Wang", sent: 0, received: 1));
        var contacts = new FakeContacts([new RecipientContactAddress("ming.wang@example.org", null)]);

        IReadOnlyList<RecipientSuggestion> found = await new HistoryRecipientSuggestions(history, contacts).FindAsync([Work], "wang", 8, Token);

        Assert.Equal(["bob@example.com", "carol@example.com", "ming.wang@example.org"], found.Select(suggestion => suggestion.Address));
        Assert.Equal((0L, true), (found[2].Score, found[2].IsContact));
    }

    [Fact]
    public async Task Hidden_addresses_are_left_out_before_the_limit_unless_a_manual_contact_owns_them()
    {
        var history = new FakeHistory(
            Ranked("amy1@example.com", "Amy One", sent: 5),
            Ranked("amy2@example.com", "Amy Two", sent: 4),
            Ranked("amy3@example.com", "Amy Three", sent: 1));
        var contacts = new FakeContacts([new RecipientContactAddress("AMY3@example.com", null)], "amy1@example.com", "amy3@example.com");
        var suggestions = new HistoryRecipientSuggestions(history, contacts);

        IReadOnlyList<RecipientSuggestion> one = await suggestions.FindAsync([Work], "amy", 1, Token);
        IReadOnlyList<RecipientSuggestion> all = await suggestions.FindAsync([Work], "amy", 8, Token);

        Assert.Equal(["amy2@example.com"], one.Select(suggestion => suggestion.Address));
        Assert.Equal(["amy2@example.com", "amy3@example.com"], all.Select(suggestion => suggestion.Address));
        Assert.Equal(("Amy Three", 10L, true), (all[1].DisplayName, all[1].Score, all[1].IsContact));
    }

    [Fact]
    public void Merging_takes_the_contact_name_and_marks_the_result_as_a_contact()
    {
        RecipientSuggestion[] candidates =
        [
            new("ming@example.com", "Wang Ming", 30, MailFixture.Start),
            new("MING@example.com", "小明", 0, DateTimeOffset.MinValue) { IsContact = true },
            new("li@example.com", "Li", 30, MailFixture.Start.AddHours(1)),
        ];

        IReadOnlyList<RecipientSuggestion> merged = RecipientMatching.Merge(candidates, 8);

        Assert.Equal(["ming@example.com", "li@example.com"], merged.Select(suggestion => suggestion.Address));
        Assert.Equal(("小明", 30L, true, MailFixture.Start), (merged[0].DisplayName, merged[0].Score, merged[0].IsContact, merged[0].LastSeenAt));
    }

    [Fact]
    public async Task The_registered_suggestions_use_the_contact_book_when_it_is_registered()
    {
        using var fixture = new ContactFixture();
        (AccountId account, _) = await fixture.Mail.AccountAsync();
        fixture.History(account, "amy@example.com", "Amy", sent: 1);
        fixture.History(account, "andy@example.com", "Andy", sent: 9);
        await fixture.Book.HideAsync("andy@example.com", Token);
        await fixture.CreateAsync("Anna", "anna@example.org");

        IRecipientSuggestions suggestions = new ServiceCollection()
            .AddSingleton<IRecipientHistoryReader>(new StorageRecipientHistoryReader(fixture.Mail.Storage))
            .AddRecipientSuggestions()
            .AddSingleton<IStorageReader>(fixture.Mail.Storage)
            .AddSingleton<IStorageWriter>(fixture.Mail.Storage)
            .AddSingleton<TimeProvider>(fixture.Mail.MailTime)
            .AddContacts()
            .BuildServiceProvider()
            .GetRequiredService<IRecipientSuggestions>();

        IReadOnlyList<RecipientSuggestion> found = await suggestions.FindAsync([account], "an", 8, Token);

        Assert.Equal(["anna@example.org"], found.Select(suggestion => suggestion.Address));
        Assert.Equal(["amy@example.com", "anna@example.org"], (await suggestions.FindAsync([account], "a", 8, Token)).Select(suggestion => suggestion.Address));
    }

    private static RankedRecipient Ranked(string address, string? name, long sent, long received = 0, int hour = 0) =>
        new(address, name, sent, received, MailFixture.Start.AddHours(hour));

    /// <summary>一個帳號的收件者歷史，依加入的順序視為已排名。</summary>
    private sealed class FakeHistory(params RankedRecipient[] rows) : IRecipientHistoryReader
    {
        public Task<IReadOnlyList<RankedRecipient>> FindAsync(AccountId account, string prefix, int limit, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<RankedRecipient>>(account == Work ? [.. rows.Take(limit)] : []);
    }

    private sealed class FakeContacts(IReadOnlyList<RecipientContactAddress> addresses, params string[] hidden) : IRecipientContactSource
    {
        public Task<RecipientContactSnapshot> GetAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new RecipientContactSnapshot(addresses, new HashSet<string>(hidden, StringComparer.Ordinal)));
    }
}
