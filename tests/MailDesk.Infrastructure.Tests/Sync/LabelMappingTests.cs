using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Tests.Storage.Mail;

namespace MailDesk.Infrastructure.Tests.Sync;

/// <summary>X-GM-LABELS 的名稱到標籤集合的對應，以及不認得的名稱新增為標籤集合。</summary>
public sealed class LabelMappingTests
{
    private static readonly FolderId Inbox = new(10);
    private static readonly FolderId Sent = new(11);
    private static readonly FolderId Drafts = new(12);
    private static readonly FolderId Important = new(13);
    private static readonly FolderId Work = new(20);
    private static readonly FolderId Nested = new(21);

    [Theory]
    [InlineData("\\Inbox", 10)]
    [InlineData("\\INBOX", 10)]
    [InlineData("\\Sent", 11)]
    [InlineData("\\Draft", 12)]
    [InlineData("\\Important", 13)]
    [InlineData("Work", 20)]
    [InlineData("Clients/North", 21)]
    public void A_label_value_maps_to_its_label_collection(string value, long expected)
    {
        LabelResolution resolution = Directory().Resolve([GmailLabel.Classify(value)]);

        Assert.Equal([new FolderId(expected)], resolution.Labels);
        Assert.Empty(resolution.UnknownPaths);
    }

    [Theory]
    [InlineData("\\Starred")]
    [InlineData("\\Trash")]
    [InlineData("\\Spam")]
    public void Starred_trash_and_spam_are_skipped_because_flags_and_folders_express_them(string value)
    {
        LabelResolution resolution = Directory().Resolve([GmailLabel.Classify(value)]);

        Assert.Empty(resolution.Labels);
        Assert.Empty(resolution.UnknownPaths);
    }

    [Fact]
    public void Unknown_names_are_reported_once_and_duplicates_map_once()
    {
        LabelResolution resolution = Directory().Resolve(
            [.. new[] { "Work", "New label", "\\Inbox", "Work", "New label", "Another/Child" }.Select(GmailLabel.Classify)]);

        Assert.Equal([Work, Inbox], resolution.Labels);
        Assert.Equal(["New label", "Another/Child"], resolution.UnknownPaths);
    }

    [Fact]
    public void Names_are_compared_exactly()
    {
        LabelResolution resolution = Directory().Resolve([GmailLabel.Classify("work")]);

        Assert.Empty(resolution.Labels);
        Assert.Equal(["work"], resolution.UnknownPaths);
    }

    [Fact]
    public void A_system_label_without_a_listed_collection_is_skipped()
    {
        var directory = new LabelDirectory(new Dictionary<string, FolderId>(), new Dictionary<GmailSystemLabel, FolderId> { [GmailSystemLabel.Inbox] = Inbox }, "/");

        LabelResolution resolution = directory.Resolve([GmailLabel.Classify("\\Important"), GmailLabel.Classify("\\Inbox")]);

        Assert.Equal([Inbox], resolution.Labels);
        Assert.Empty(resolution.UnknownPaths);
    }

    [Fact]
    public void A_clone_is_independent_of_the_original()
    {
        LabelDirectory original = Directory();
        LabelDirectory clone = original.Clone();
        clone.Add("Later", new FolderId(30));

        Assert.Equal([new FolderId(30)], clone.Resolve([GmailLabel.Classify("Later")]).Labels);
        Assert.Equal(["Later"], original.Resolve([GmailLabel.Classify("Later")]).UnknownPaths);
    }

    [Fact]
    public async Task Writing_a_message_with_an_unknown_label_creates_the_label_with_the_accounts_delimiter_and_assigns_it()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync(usesLabels: true);
        FolderId all = await fixture.CollectionAsync(account, "[Gmail]/All Mail", CollectionRole.All);
        FolderId inbox = await fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox, CollectionKind.Label);
        var directory = new LabelDirectory(
            new Dictionary<string, FolderId> { ["INBOX"] = inbox },
            new Dictionary<GmailSystemLabel, FolderId> { [GmailSystemLabel.Inbox] = inbox },
            "/");
        var summary = new FullMessageSummary
        {
            Uid = 7,
            Flags = ImapFlagSet.Seen,
            GmailMessageId = 1_234_567,
            GmailThreadId = 7_654_321,
            Envelope = new ImapEnvelope { Subject = "Hello", MessageId = "m1@example.com", From = [new EnvelopeAddress(null, "alice@example.com")] },
            Labels = [GmailLabel.Classify("\\Inbox"), GmailLabel.Classify("Projects/New")],
        };

        var writer = new FolderSyncWriter(fixture.Store, account, all, uidValidity: 3, directory);
        StoredMessage stored = await fixture.WriteAsync(t => writer.WriteMessage(t, summary, IncomingMessageMapper.Map(summary)));

        Assert.True(writer.LabelsCreated);
        (long id, string delimiter, string role) = fixture.Query<(long, string, string)>(
            "SELECT id, delimiter, role FROM folder WHERE account_id = @account AND kind = 'label' AND path = 'Projects/New'", new { account = account.Value }).Single();
        Assert.Equal(("/", "general"), (delimiter, role));
        Assert.Equal(new[] { inbox.Value, id }.Order(), fixture.Query<long>("SELECT label_id FROM message_label WHERE message_id = @id ORDER BY label_id", new { id = stored.Id.Value }));
        Assert.Equal([new FolderId(id)], directory.Resolve([GmailLabel.Classify("Projects/New")]).Labels);
        Assert.Equal((3L, 7L, 1L), fixture.Query<(long, long, long)>("SELECT uid_validity, uid, flags FROM placement WHERE message_id = @id", new { id = stored.Id.Value }).Single());
        fixture.AssertConsistent();
    }

    [Fact]
    public async Task Updating_flags_replaces_the_labels_as_a_whole_and_keeps_them_when_the_server_sent_none()
    {
        using var fixture = new MailFixture();
        AccountId account = await fixture.AddAccountAsync(usesLabels: true);
        FolderId all = await fixture.CollectionAsync(account, "[Gmail]/All Mail", CollectionRole.All);
        FolderId inbox = await fixture.CollectionAsync(account, "INBOX", CollectionRole.Inbox, CollectionKind.Label);
        FolderId work = await fixture.CollectionAsync(account, "Work", CollectionRole.General, CollectionKind.Label);
        var directory = new LabelDirectory(
            new Dictionary<string, FolderId> { ["INBOX"] = inbox, ["Work"] = work },
            new Dictionary<GmailSystemLabel, FolderId> { [GmailSystemLabel.Inbox] = inbox },
            "/");
        StoredMessage stored = await fixture.DeliverAsync(account, all, TestMail.Message("<a@x>", providerMessageId: "1"), uid: 5, uidValidity: 3);
        await fixture.WriteAsync(t => fixture.Store.SetLabels(t, stored.Id, [inbox]));
        var writer = new FolderSyncWriter(fixture.Store, account, all, uidValidity: 3, directory);

        await fixture.WriteAsync(t => writer.UpdateFlags(t, new FlagSummary { Uid = 5, Flags = ImapFlagSet.Flagged, Labels = [GmailLabel.Classify("Work")] }));
        Assert.Equal([work.Value], fixture.Query<long>("SELECT label_id FROM message_label WHERE message_id = @id", new { id = stored.Id.Value }));

        await fixture.WriteAsync(t => writer.UpdateFlags(t, new FlagSummary { Uid = 5, Flags = ImapFlagSet.Seen }));
        Assert.Equal([work.Value], fixture.Query<long>("SELECT label_id FROM message_label WHERE message_id = @id", new { id = stored.Id.Value }));
        Assert.Equal(1L, fixture.Scalar<long>("SELECT flags FROM placement WHERE message_id = @id", new { id = stored.Id.Value }));
        Assert.False(await fixture.WriteAsync(t => writer.UpdateFlags(t, new FlagSummary { Uid = 99, Flags = ImapFlagSet.Seen })));
        Assert.False(writer.LabelsCreated);
        fixture.AssertConsistent();
    }

    [Theory]
    [InlineData(ImapFlagSet.None, new string[0], PlacementFlagSet.None)]
    [InlineData(ImapFlagSet.Seen | ImapFlagSet.Flagged | ImapFlagSet.Draft | ImapFlagSet.Answered, new string[0], PlacementFlagSet.Seen | PlacementFlagSet.Flagged | PlacementFlagSet.Draft | PlacementFlagSet.Answered)]
    [InlineData(ImapFlagSet.Deleted, new[] { "$Forwarded" }, PlacementFlagSet.Forwarded)]
    [InlineData(ImapFlagSet.None, new[] { "$forwarded", "$Junk", "$MDNSent" }, PlacementFlagSet.Forwarded)]
    public void Imap_flags_map_to_placement_flags_and_other_keywords_are_not_kept(ImapFlagSet flags, string[] keywords, PlacementFlagSet expected)
    {
        Assert.Equal(expected, FolderSyncWriter.MapFlags(flags, keywords));
    }

    private static LabelDirectory Directory() => new(
        new Dictionary<string, FolderId>
        {
            ["INBOX"] = Inbox,
            ["[Gmail]/Sent Mail"] = Sent,
            ["[Gmail]/Drafts"] = Drafts,
            ["[Gmail]/Important"] = Important,
            ["Work"] = Work,
            ["Clients/North"] = Nested,
        },
        new Dictionary<GmailSystemLabel, FolderId>
        {
            [GmailSystemLabel.Inbox] = Inbox,
            [GmailSystemLabel.Sent] = Sent,
            [GmailSystemLabel.Drafts] = Drafts,
            [GmailSystemLabel.Important] = Important,
        },
        "/");
}
