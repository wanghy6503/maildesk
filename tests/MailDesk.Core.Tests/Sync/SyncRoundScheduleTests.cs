using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using static MailDesk.Core.Tests.Sync.SyncTestKit;

namespace MailDesk.Core.Tests.Sync;

/// <summary>一輪的資料夾順序、下一輪的時機與孤兒清除的時間界線。</summary>
public sealed class SyncRoundScheduleTests
{
    [Fact]
    public void A_full_round_visits_inbox_sent_drafts_archive_general_folders_by_path_junk_and_trash()
    {
        SyncedFolder[] folders =
        [
            new(new FolderId(1), FolderRole.Trash, "Deleted Items"),
            new(new FolderId(2), FolderRole.General, "Work/B"),
            new(new FolderId(3), FolderRole.Inbox, "INBOX"),
            new(new FolderId(4), FolderRole.Junk, "Junk"),
            new(new FolderId(5), FolderRole.General, "A"),
            new(new FolderId(6), FolderRole.Archive, "Archive"),
            new(new FolderId(7), FolderRole.Drafts, "Drafts"),
            new(new FolderId(8), FolderRole.Sent, "Sent"),
        ];

        IReadOnlyList<SyncedFolder> order = SyncRoundSchedule.Order(folders);

        Assert.Equal(["INBOX", "Sent", "Drafts", "Archive", "A", "Work/B", "Junk", "Deleted Items"], order.Select(folder => folder.Path));
    }

    [Fact]
    public void An_account_with_labels_visits_all_mail_junk_and_trash()
    {
        SyncedFolder[] folders =
        [
            new(new FolderId(1), FolderRole.Trash, "[Gmail]/Trash"),
            new(new FolderId(2), FolderRole.Junk, "[Gmail]/Spam"),
            new(new FolderId(3), FolderRole.General, "[Gmail]/All Mail"),
        ];

        Assert.Equal(["[Gmail]/All Mail", "[Gmail]/Spam", "[Gmail]/Trash"], SyncRoundSchedule.Order(folders).Select(folder => folder.Path));
    }

    [Fact]
    public void The_next_full_round_starts_at_once_while_work_remains_and_otherwise_after_two_minutes()
    {
        Assert.Equal(new NextRound(NextRoundKind.Immediately, TimeSpan.Zero), SyncRoundSchedule.AfterFullRound(anyFolderHasMoreWork: true));
        Assert.Equal(new NextRound(NextRoundKind.AfterDelay, TimeSpan.FromMinutes(2)), SyncRoundSchedule.AfterFullRound(anyFolderHasMoreWork: false));
    }

    [Fact]
    public void Quick_sync_waits_for_an_idle_notification_or_polls_every_sixty_seconds()
    {
        Assert.Equal(new NextRound(NextRoundKind.OnIdleNotification, TimeSpan.Zero), SyncRoundSchedule.AfterQuickSync(idleSupported: true));
        Assert.Equal(new NextRound(NextRoundKind.AfterDelay, TimeSpan.FromSeconds(60)), SyncRoundSchedule.AfterQuickSync(idleSupported: false));
    }

    [Fact]
    public void Orphans_are_not_swept_until_every_synced_folder_succeeded_once_in_this_run()
    {
        OrphanSweepDecision decision = OrphanSweep.Decide(Now, [Now - TimeSpan.FromMinutes(5), null]);

        Assert.False(decision.CanSweep);
        Assert.Null(decision.OrphanedBefore);
        Assert.False(OrphanSweep.Decide(Now, []).CanSweep);
    }

    [Fact]
    public void The_sweep_boundary_is_the_earlier_of_a_day_ago_and_the_oldest_last_successful_round_start()
    {
        OrphanSweepDecision recent = OrphanSweep.Decide(Now, [Now - TimeSpan.FromMinutes(5), Now - TimeSpan.FromMinutes(1)]);
        OrphanSweepDecision lagging = OrphanSweep.Decide(Now, [Now - TimeSpan.FromMinutes(5), Now - TimeSpan.FromDays(3)]);

        Assert.Equal(new OrphanSweepDecision(true, Now - TimeSpan.FromHours(24)), recent);
        Assert.Equal(new OrphanSweepDecision(true, Now - TimeSpan.FromDays(3)), lagging);
    }

    [Fact]
    public void A_folder_round_succeeds_for_the_sweep_unless_a_step_before_backfill_and_verification_was_incomplete()
    {
        FolderRound changes = Start(Synced(modSeq: 900), Server(modSeq: 950), QResync);
        FolderRound backfill = Start(Synced(uidNext: 2001, syncedMin: 1251), Server(uidNext: 2001), Plain, memory: Quiet());

        StepOutcome failedChanges = changes.Apply(StepResult.Fetched([], complete: false), Local());
        StepOutcome failedBackfill = backfill.Apply(StepResult.Fetched([], complete: false), Local());

        Assert.False(failedChanges.Next.CoreStepsCompleted);
        Assert.True(failedBackfill.Next.CoreStepsCompleted);
        Assert.Equal(Now, failedBackfill.Next.StartedAt);
    }
}
