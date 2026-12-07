using MailDesk.Core.LocalArchive;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;

namespace MailDesk.Core.Tests.LocalArchive;

/// <summary>
/// 本機封存的動作策略：刪除一律是永久刪除、只能在本機封存的資料夾之間搬移、需要伺服器角色的動作略過或不可用，
/// 標記與搬移的範圍與有伺服器的帳號相同。
/// </summary>
public sealed class LocalArchiveActionsTests
{
    private static readonly AccountId Archive = new(9);
    private static readonly FolderId Imported = new(91);
    private static readonly FolderId Projects = new(92);
    private static readonly FolderId Elsewhere = new(5);
    private static readonly DateTimeOffset Start = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly AccountFacts Facts = new(
        Archive,
        usesLabels: false,
        canOperate: true,
        [new CollectionFacts(Imported, FolderRole.General, IsLabel: false), new CollectionFacts(Projects, FolderRole.General, IsLabel: false)])
    {
        IsLocalArchive = true,
    };

    private static readonly MailboxView ImportedView = new(MailboxViewKind.Folder, Archive, Imported);
    private static readonly MailboxView ProjectsView = new(MailboxViewKind.Folder, Archive, Projects);

    public static TheoryData<MailAction, MailboxView, MailActionKind?> Resolutions => new()
    {
        { new MailAction(MailActionKind.Delete), ImportedView, MailActionKind.DeletePermanently },
        { new MailAction(MailActionKind.DeletePermanently), new MailboxView(MailboxViewKind.AllMail), MailActionKind.DeletePermanently },
        { new MailAction(MailActionKind.MarkRead), ImportedView, MailActionKind.MarkRead },
        { new MailAction(MailActionKind.Star), new MailboxView(MailboxViewKind.Starred), MailActionKind.Star },
        { new MailAction(MailActionKind.RemoveFromView), new MailboxView(MailboxViewKind.Starred), MailActionKind.Unstar },
        { new MailAction(MailActionKind.RemoveFromView), ImportedView, null },
        { new MailAction(MailActionKind.MoveToFolder, Projects), ImportedView, MailActionKind.MoveToFolder },
        { new MailAction(MailActionKind.DropOn, Projects), ImportedView, MailActionKind.MoveToFolder },
        { new MailAction(MailActionKind.MoveToFolder, Elsewhere), ImportedView, null },
        { new MailAction(MailActionKind.Archive), ImportedView, null },
        { new MailAction(MailActionKind.MarkJunk), ImportedView, null },
    };

    [Theory]
    [MemberData(nameof(Resolutions))]
    public void Actions_resolve_to_what_the_archive_can_do(MailAction action, MailboxView view, MailActionKind? expected)
    {
        Assert.Equal(expected, LocalArchiveActions.ResolveKind(action, view, Facts));
        Assert.Equal(expected, MailActionPlanner.ResolveKind(action, view, Facts));
    }

    [Fact]
    public void Marking_read_covers_every_unread_message_and_unread_only_the_last_one()
    {
        ArchivedThreadFacts thread = Thread(1, Message(1, Imported, seen: false), Message(2, Imported, seen: false), Message(3, Imported, seen: true));

        ArchivePlan read = LocalArchiveActions.Plan(new MailAction(MailActionKind.MarkRead), ImportedView, [thread], Facts);
        ArchivePlan unread = LocalArchiveActions.Plan(new MailAction(MailActionKind.MarkUnread), ImportedView, [thread], Facts);

        Assert.Equal(
            [new ArchiveFlagChange(new MessageId(1), Imported, MailFlagKind.Seen, true), new ArchiveFlagChange(new MessageId(2), Imported, MailFlagKind.Seen, true)],
            read.Changes);
        Assert.Equal([new ArchiveFlagChange(new MessageId(3), Imported, MailFlagKind.Seen, false)], unread.Changes);
        Assert.Equal([thread.Id], unread.Changed);
    }

    [Fact]
    public void Starring_marks_the_last_message_only_when_none_is_starred_and_unstarring_clears_every_star()
    {
        ArchivedThreadFacts plain = Thread(1, Message(1, Imported), Message(2, Imported));
        ArchivedThreadFacts starred = Thread(2, Message(3, Imported, flagged: true), Message(4, Imported, flagged: true));

        ArchivePlan star = LocalArchiveActions.Plan(new MailAction(MailActionKind.Star), ImportedView, [plain, starred], Facts);
        ArchivePlan unstar = LocalArchiveActions.Plan(new MailAction(MailActionKind.Unstar), ImportedView, [starred], Facts);

        Assert.Equal([new ArchiveFlagChange(new MessageId(2), Imported, MailFlagKind.Flagged, true)], star.Changes);
        Assert.Equal([plain.Id], star.Changed);
        Assert.Equal([starred.Id], star.Unchanged);
        Assert.Equal(2, unstar.Changes.Count);
    }

    [Fact]
    public void In_a_folder_view_only_messages_in_that_folder_move_or_are_deleted_and_elsewhere_the_whole_thread()
    {
        ArchivedThreadFacts thread = Thread(1, Message(1, Imported), Message(2, Projects));

        ArchivePlan moveFromImported = LocalArchiveActions.Plan(new MailAction(MailActionKind.MoveToFolder, Projects), ImportedView, [thread], Facts);
        ArchivePlan deleteInProjects = LocalArchiveActions.Plan(new MailAction(MailActionKind.Delete), ProjectsView, [thread], Facts);
        ArchivePlan deleteEverywhere = LocalArchiveActions.Plan(new MailAction(MailActionKind.Delete), new MailboxView(MailboxViewKind.AllMail), [thread], Facts);

        Assert.Equal([new ArchiveMove(new MessageId(1), Imported, Projects)], moveFromImported.Changes);
        Assert.Equal([new ArchiveDeletion(new MessageId(2))], deleteInProjects.Changes);
        Assert.Equal([new ArchiveDeletion(new MessageId(1)), new ArchiveDeletion(new MessageId(2))], deleteEverywhere.Changes);
    }

    [Fact]
    public void A_single_message_command_acts_only_on_that_message()
    {
        ArchivedThreadFacts thread = Thread(1, Message(1, Imported, seen: true), Message(2, Imported, seen: true));

        ArchivePlan plan = LocalArchiveActions.Plan(new MailAction(MailActionKind.Delete, message: new MessageId(1)), ImportedView, [thread], Facts);

        Assert.Equal([new ArchiveDeletion(new MessageId(1))], plan.Changes);
    }

    [Theory]
    [InlineData(MailActionKind.Archive, SkipReason.NoArchiveFolder)]
    [InlineData(MailActionKind.MarkJunk, SkipReason.NoJunkFolder)]
    [InlineData(MailActionKind.MarkNotJunk, SkipReason.NotApplicableInView)]
    [InlineData(MailActionKind.RemoveFromView, SkipReason.NotApplicableInView)]
    public void Actions_that_need_a_server_role_skip_every_thread(MailActionKind kind, SkipReason reason)
    {
        ArchivedThreadFacts thread = Thread(1, Message(1, Imported));

        ArchivePlan plan = LocalArchiveActions.Plan(new MailAction(kind), ImportedView, [thread], Facts);

        Assert.Empty(plan.Changes);
        Assert.Equal([new SkippedThread(thread.Id, reason)], plan.Skipped);
    }

    [Fact]
    public void Moving_to_a_folder_of_another_account_is_skipped()
    {
        ArchivedThreadFacts thread = Thread(1, Message(1, Imported));

        ArchivePlan plan = LocalArchiveActions.Plan(new MailAction(MailActionKind.MoveToFolder, Elsewhere), ImportedView, [thread], Facts);

        Assert.Equal([new SkippedThread(thread.Id, SkipReason.OtherAccount)], plan.Skipped);
    }

    [Theory]
    [InlineData(MailActionKind.Archive, true)]
    [InlineData(MailActionKind.MarkJunk, true)]
    [InlineData(MailActionKind.AddLabel, true)]
    [InlineData(MailActionKind.RemoveFromView, true)]
    [InlineData(MailActionKind.Delete, false)]
    [InlineData(MailActionKind.MarkRead, false)]
    [InlineData(MailActionKind.MoveToFolder, false)]
    public void Commands_that_need_a_server_role_are_unavailable_when_every_target_is_archived(MailActionKind kind, bool unavailable)
    {
        var accounts = new Dictionary<AccountId, AccountFacts> { [Archive] = Facts };

        MailActionUnavailableReason? reason = MailActionAvailability.Evaluate(kind, ImportedView, accounts);

        Assert.Equal(unavailable ? MailActionUnavailableReason.LocalArchive : null, reason);
    }

    [Fact]
    public void Removing_from_the_starred_view_stays_available_for_archived_threads()
    {
        var accounts = new Dictionary<AccountId, AccountFacts> { [Archive] = Facts };

        Assert.Null(MailActionAvailability.Evaluate(MailActionKind.RemoveFromView, new MailboxView(MailboxViewKind.Starred), accounts));
    }

    private static ArchivedThreadFacts Thread(long id, params ArchivedMessageFacts[] messages) => new(new ThreadId(id), messages);

    private static ArchivedMessageFacts Message(long id, FolderId folder, bool seen = true, bool flagged = false) =>
        new(new MessageId(id), Start.AddMinutes(id), folder, seen, flagged);
}
