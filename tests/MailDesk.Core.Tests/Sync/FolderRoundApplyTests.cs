using MailDesk.Core.Sync;
using static MailDesk.Core.Tests.Sync.SyncTestKit;

namespace MailDesk.Core.Tests.Sync;

/// <summary>步驟結果的套用：檢查點如何推進、哪些副本被移除、接下來的步驟與記憶體中的狀態。</summary>
public sealed class FolderRoundApplyTests
{
    [Fact]
    public void Vanished_uids_in_the_synced_range_are_removed_and_changed_uids_without_a_copy_are_fetched_in_full()
    {
        FolderRound round = Start(Synced(modSeq: 900), Server(modSeq: 950), QResync);

        StepOutcome outcome = round.Apply(StepResult.Fetched([5, 7], complete: true, vanished: [3, 600]), Local(3, 5));

        Assert.Equal([3u], outcome.RemovedUids);
        Assert.Equal(["Summaries Changes {7}", "Advance 950"], Plan(outcome.Next));
        Assert.Equal(900ul, outcome.Checkpoint.HighestModSeq);
    }

    [Fact]
    public void A_changed_since_response_lists_only_changed_messages_so_absent_copies_are_not_deleted()
    {
        FolderRound round = Start(Synced(modSeq: 900), Server(modSeq: 950, count: 500), CondStore);

        StepOutcome outcome = round.Apply(StepResult.Fetched([5], complete: true), Local(3, 5));

        Assert.Empty(outcome.RemovedUids);
    }

    [Fact]
    public void Modseq_advances_to_the_round_start_value_only_after_the_changes_were_written()
    {
        FolderRound round = Start(Synced(modSeq: 900), Server(modSeq: 950), QResync);

        StepOutcome changes = ApplyComplete(round);
        Assert.Equal(900ul, changes.Checkpoint.HighestModSeq);
        StepOutcome advance = ApplyComplete(changes.Next);

        Assert.Equal(950ul, advance.Checkpoint.HighestModSeq);
        Assert.True(advance.Next.IsFinished);
    }

    [Fact]
    public void An_incomplete_changes_response_applies_its_vanished_uids_but_keeps_the_baseline()
    {
        FolderRound round = Start(Synced(modSeq: 900), Server(modSeq: 950), QResync);

        StepOutcome outcome = round.Apply(StepResult.Fetched([5], complete: false, vanished: [3]), Local(3, 5));

        Assert.Equal([3u], outcome.RemovedUids);
        Assert.Null(outcome.Next.Current);
        Assert.Equal(900ul, outcome.Checkpoint.HighestModSeq);
        Assert.False(outcome.Next.CoreStepsCompleted);
    }

    [Fact]
    public void Opening_with_a_newer_modseq_keeps_the_plan_and_the_round_start_value()
    {
        FolderRound round = Start(Synced(modSeq: 900), Server(modSeq: 950), QResync);

        FolderRound opened = round.Opened(Server(modSeq: 990));

        Assert.Same(round, opened);
        Assert.Equal(["Flags Changes 1:500 since 900 vanished", "Advance 950"], Plan(opened));
    }

    [Fact]
    public void A_complete_scan_infers_deletions_in_its_range_and_an_incomplete_one_does_not()
    {
        FolderScanMemory memory = Quiet() with { LastShallowScanAt = null };
        FolderRound round = Start(Synced(), Server(), Plain, memory: memory);

        StepOutcome complete = round.Apply(StepResult.Fetched([200, 300], complete: true), Local(200, 250, 300));
        StepOutcome incomplete = round.Apply(StepResult.Fetched([300], complete: false), Local(200, 250, 300));

        Assert.Equal([250u], complete.RemovedUids);
        Assert.Empty(incomplete.RemovedUids);
        Assert.Equal(Now, complete.Next.Memory.LastShallowScanAt);
        Assert.Null(incomplete.Next.Memory.LastShallowScanAt);
    }

    [Fact]
    public void A_complete_scan_of_the_newest_copies_infers_deletions_only_among_the_requested_uids()
    {
        uint[] newest = [.. Enumerable.Range(0, 400).Select(i => 100_000u - (uint)(i * 200))];
        FolderScanMemory memory = Quiet(count: 400) with { LastShallowScanAt = null };
        FolderRound round = Start(Synced(uidNext: 100_001), Server(uidNext: 100_001, count: 400), Plain, memory: memory, localCount: 400, newest: newest);
        uint[] present = [.. newest.Where(uid => uid != 99_800)];

        // 99_900 是集合之間的另一份副本，不在這次抓取的集合中，回應沒有它不代表它被刪除
        StepOutcome complete = round.Apply(StepResult.Fetched(present, complete: true), Local([.. newest, 99_900]));
        StepOutcome incomplete = round.Apply(StepResult.Fetched(present[..10], complete: false), Local(newest));

        Assert.Equal([99_800u], complete.RemovedUids);
        Assert.Equal(Now, complete.Next.Memory.LastShallowScanAt);
        Assert.Empty(incomplete.RemovedUids);
        Assert.Null(incomplete.Next.Memory.LastShallowScanAt);
    }

    [Fact]
    public void A_scan_that_finds_a_message_without_a_copy_in_the_synced_range_fetches_it_in_full()
    {
        FolderScanMemory memory = Quiet() with { LastShallowScanAt = null };
        FolderRound round = Start(Synced(), Server(), Plain, memory: memory);

        StepOutcome outcome = round.Apply(StepResult.Fetched([200, 300, 310], complete: true), Local(200, 300));

        Assert.Equal(["Summaries ShallowScan {310}"], Plan(outcome.Next));
    }

    [Fact]
    public void Deletions_are_identified_by_uid_so_shifted_sequence_numbers_do_not_matter()
    {
        // 第一封被刪除後，其餘郵件的序號都減一；只以 UID 比對，所以只有 UID 10 被移除
        FolderRound round = Start(Synced(modSeq: 900), Server(modSeq: 900, count: 2), CondStore, localCount: 3);

        StepOutcome outcome = round.Apply(StepResult.Searched([20, 30], complete: true), Local(10, 20, 30));

        Assert.Equal([10u], outcome.RemovedUids);
    }

    [Fact]
    public void An_incomplete_search_removes_nothing()
    {
        FolderRound round = Start(Synced(modSeq: 900), Server(modSeq: 900, count: 2), CondStore, localCount: 3);

        StepOutcome outcome = round.Apply(StepResult.Searched([20], complete: false), Local(10, 20, 30));

        Assert.Empty(outcome.RemovedUids);
    }

    [Fact]
    public void A_count_that_differs_from_the_local_copies_searches_the_existing_uids_and_an_equal_one_does_not()
    {
        var capabilities = new ServerCapabilities { CondStore = true, ESearch = true };
        FolderScanMemory due = Quiet() with { LastPresenceCheckAt = null };
        FolderRound round = Start(Synced(syncedMin: 101, modSeq: 900), Server(modSeq: 900), capabilities, memory: due);

        StepOutcome differs = round.Apply(StepResult.Counted(398, complete: true), LocalCopies.Counted(400));
        StepOutcome equal = round.Apply(StepResult.Counted(400, complete: true), LocalCopies.Counted(400));

        Assert.Equal(["Search 101:500", "Summaries Backfill 1:100"], Plan(differs.Next));
        Assert.Equal(["Summaries Backfill 1:100"], Plan(equal.Next));
        Assert.Equal(Now, equal.Next.Memory.LastPresenceCheckAt);
        Assert.Null(differs.Next.Memory.LastPresenceCheckAt);
    }

    [Fact]
    public void After_new_mail_the_presence_comparison_uses_the_local_count_supplied_at_that_step()
    {
        FolderRound round = Start(Synced(modSeq: 900), Server(uidNext: 601, modSeq: 950, count: 590), CondStore, localCount: 500);
        round = ApplyComplete(round).Next;
        StepOutcome newMail = round.Apply(StepResult.Fetched([501, 600], complete: true), Local());
        Assert.Equal(601u, newMail.Checkpoint.UidNext);
        FolderRound compare = newMail.Next;

        StepOutcome differs = compare.Apply(StepResult.Done, LocalCopies.Counted(592));
        StepOutcome equal = compare.Apply(StepResult.Done, LocalCopies.Counted(590));

        Assert.Equal(["Search 1:600", "Advance 950"], Plan(differs.Next));
        Assert.Equal(["Advance 950"], Plan(equal.Next));
    }

    [Fact]
    public void A_complete_new_mail_batch_advances_uidnext_past_it_and_removes_earlier_partial_copies_that_vanished()
    {
        FolderRound round = Start(Synced(modSeq: 900), Server(uidNext: 3001, modSeq: 900, count: 3000), QResync);

        StepOutcome outcome = round.Apply(StepResult.Fetched([501, 502], complete: true), Local(600));

        Assert.Equal(1525u, outcome.Checkpoint.UidNext);
        Assert.Equal([600u], outcome.RemovedUids);
    }

    [Fact]
    public void An_incomplete_new_mail_batch_keeps_uidnext_and_drops_the_later_batches_and_the_comparison()
    {
        FolderRound round = Start(Synced(modSeq: 900), Server(uidNext: 3001, modSeq: 950, count: 2900), CondStore, localCount: 500);
        round = ApplyComplete(round).Next;

        StepOutcome outcome = round.Apply(StepResult.Fetched([501], complete: false), Local());

        Assert.Equal(501u, outcome.Checkpoint.UidNext);
        Assert.Empty(outcome.RemovedUids);
        Assert.Equal(["Advance 950"], Plan(outcome.Next));
    }

    [Fact]
    public void A_complete_backfill_segment_lowers_the_synced_minimum_to_its_lower_bound()
    {
        FolderRound round = Start(Synced(uidNext: 2001, syncedMin: 1251), Server(uidNext: 2001), Plain, memory: Quiet());

        StepOutcome complete = round.Apply(StepResult.Fetched([300], complete: true), Local(400));
        StepOutcome incomplete = round.Apply(StepResult.Fetched([300], complete: false), Local(400));

        Assert.Equal(227u, complete.Checkpoint.SyncedMinUid);
        Assert.Equal([400u], complete.RemovedUids);
        Assert.True(complete.Next.HasMoreWork);
        Assert.Equal(1251u, incomplete.Checkpoint.SyncedMinUid);
        Assert.Empty(incomplete.RemovedUids);
        Assert.False(incomplete.Next.HasMoreWork);
        Assert.True(incomplete.Next.CoreStepsCompleted);
    }

    [Fact]
    public void Completing_the_backfill_makes_the_verification_due_so_the_next_round_starts_at_once()
    {
        FolderRound round = Start(Synced(uidNext: 2001, syncedMin: 100, verified: false), Server(uidNext: 2001), Plain, memory: Quiet());

        FolderRound finished = RunToEnd(round);

        Assert.True(finished.Checkpoint!.BackfillComplete);
        Assert.True(finished.HasMoreWork);
    }

    [Fact]
    public void Discarding_the_baseline_clears_the_modseq_and_the_verification_time()
    {
        FolderRound round = Start(Synced(modSeq: 900), Server(modSeq: 800), CondStore);

        StepOutcome outcome = ApplyComplete(round);

        Assert.Null(outcome.Checkpoint.HighestModSeq);
        Assert.Null(outcome.Checkpoint.VerifiedAt);
    }

    [Fact]
    public void An_incomplete_baseline_scan_does_not_establish_a_baseline()
    {
        FolderRound round = Start(Synced(modSeq: null), Server(modSeq: 950), CondStore);

        StepOutcome outcome = round.Apply(StepResult.Fetched([1], complete: false), Local(1));

        Assert.DoesNotContain(outcome.Next.RemainingSteps, step => step is AdvanceModSeqStep);
    }

    [Fact]
    public void Verification_repairs_missing_copies_removes_extra_ones_and_records_the_time_after_every_batch_completed()
    {
        FolderRound round = Start(Synced(verifiedAt: Now - TimeSpan.FromHours(25)), Server(), Plain, memory: Quiet());

        StepOutcome scanned = round.Apply(StepResult.Fetched([1, 2, 3], complete: true), Local(1, 3, 4));
        Assert.Equal([4u], scanned.RemovedUids);
        Assert.Equal(["Summaries Verification {2}", "RecordVerification"], Plan(scanned.Next));
        StepOutcome repaired = ApplyComplete(scanned.Next, 2);
        StepOutcome recorded = ApplyComplete(repaired.Next);

        Assert.Equal(Now, recorded.Checkpoint.VerifiedAt);
    }

    [Fact]
    public void An_incomplete_verification_does_not_record_the_time()
    {
        FolderRound round = Start(Synced(verifiedAt: Now - TimeSpan.FromHours(25)), Server(), Plain, memory: Quiet());

        StepOutcome outcome = round.Apply(StepResult.Fetched([1], complete: false), Local(1));

        Assert.True(outcome.Next.IsFinished);
        Assert.Equal(Now - TimeSpan.FromHours(25), outcome.Checkpoint.VerifiedAt);
        Assert.True(outcome.Next.CoreStepsCompleted);
    }

    [Fact]
    public void A_completed_deep_scan_records_its_time_and_counts_and_covers_the_shallow_scan()
    {
        FolderScanMemory memory = Quiet(count: 400) with { LastDeepScanAt = Now - TimeSpan.FromMinutes(11) };
        FolderRound round = Start(Synced(), Server(count: 500, unseen: 3), Plain, memory: memory);

        FolderRound finished = RunToEnd(round);

        Assert.Equal(Now, finished.Memory.LastDeepScanAt);
        Assert.Equal(Now, finished.Memory.LastShallowScanAt);
        Assert.Equal(new ServerCounts(500, 3), finished.Memory.CountsAtLastDeepScan);
        Assert.Equal(new ServerCounts(500, 3), finished.Memory.LastServerCounts);
    }

    [Fact]
    public void A_generation_change_between_status_and_opening_replans_with_a_reset()
    {
        FolderRound round = Start(Synced(), Server(uidNext: 511, count: 510), Plain, memory: Quiet());
        Assert.True(round.Current!.RequiresOpenFolder);

        FolderRound opened = round.Opened(Server(uidValidity: 9, uidNext: 20, count: 19));

        Assert.Equal("Reset V9 [20,20) M-", Describe(opened.Current!));
        Assert.Equal(9u, opened.UidValidity);
    }

    [Fact]
    public void A_reported_uidnext_below_the_checkpoint_when_opening_replans_with_a_reset_of_every_copy()
    {
        FolderRound round = Start(Synced(), Server(uidNext: 511, count: 510), Plain, memory: Quiet());

        FolderRound opened = round.Opened(Server(uidNext: 400, count: 399));

        Assert.True(((ResetGenerationStep)opened.Current!).RemoveAllCopies);
    }

    [Fact]
    public void A_status_count_that_differs_from_the_opened_count_replans_from_the_opened_state()
    {
        // Gmail 的 STATUS 對所有郵件回報的郵件數比開啟時的 EXISTS 多；以 STATUS 規劃會在每一輪都做一次存在核對
        FolderRound round = Start(Synced(modSeq: 900), Server(modSeq: 900, count: 502), CondStore, memory: Quiet(502), localCount: 500);
        Assert.Contains(Plan(round), step => step.StartsWith("Search", StringComparison.Ordinal));

        FolderRound opened = round.Opened(Server(modSeq: 900, count: 500));

        Assert.DoesNotContain(Plan(opened), step => step.StartsWith("Search", StringComparison.Ordinal));
    }

    [Fact]
    public void A_status_without_uidnext_and_unchanged_counts_opens_nothing()
    {
        FolderRound round = Start(Synced(modSeq: 900), StatusWithoutUidNext(modSeq: 900), CondStore, memory: Quiet());

        Assert.True(round.IsFinished);
    }

    [Fact]
    public void A_status_without_uidnext_and_changed_counts_opens_the_folder_and_plans_from_the_opened_state()
    {
        FolderRound round = Start(Synced(modSeq: 900), StatusWithoutUidNext(modSeq: 950, count: 503), CondStore, memory: Quiet(), localCount: 500);
        Assert.IsType<OpenFolderStep>(round.Current);
        Assert.Throws<InvalidOperationException>(() => round.Apply(StepResult.Done, LocalCopies.None));

        FolderRound opened = round.Opened(Server(uidNext: 504, estimated: true, modSeq: 950, count: 503, unseen: null));

        Assert.Equal(["Flags Changes 1:500 since 900", "Summaries NewMessages 501:503", "Compare 503 1:503", "Advance 950"], Plan(opened));
    }

    [Fact]
    public void A_plain_server_without_uidnext_is_opened_when_the_shallow_scan_is_due()
    {
        FolderScanMemory memory = Quiet() with { LastShallowScanAt = Now - TimeSpan.FromMinutes(3) };

        FolderRound round = Start(Synced(), StatusWithoutUidNext(), Plain, memory: memory);

        Assert.IsType<OpenFolderStep>(round.Current);
    }

    [Fact]
    public void A_folder_without_a_checkpoint_and_without_uidnext_is_opened_first()
    {
        FolderRound round = Start(null, StatusWithoutUidNext(count: 3), Plain, localCount: 0);

        FolderRound opened = round.Opened(Server(uidNext: 43, estimated: true, count: 3, unseen: null));

        Assert.Equal(["Reset V7 [43,43) M-", "Summaries Backfill 1:42"], Plan(opened));
    }

    [Fact]
    public void Quick_sync_never_asks_for_an_immediate_next_round()
    {
        FolderRound round = Start(Synced(uidNext: 2001, syncedMin: 1251), Server(uidNext: 2001), Plain, SyncPass.Quick, Quiet());

        Assert.False(RunToEnd(round).HasMoreWork);
    }

    [Fact]
    public void Results_of_the_wrong_kind_or_without_the_needed_local_copies_are_rejected()
    {
        FolderRound round = Start(Synced(modSeq: 900), Server(modSeq: 950), QResync);

        Assert.Throws<ArgumentException>(() => round.Apply(StepResult.Searched([1], complete: true), Local(1)));
        Assert.Throws<ArgumentException>(() => round.Apply(StepResult.Fetched([1], complete: true), LocalCopies.Counted(1)));
        Assert.Throws<InvalidOperationException>(() => RunToEnd(round).Apply(StepResult.Done, LocalCopies.None));
    }

    [Fact]
    public void Unsolicited_vanished_removes_copies_only_inside_the_synced_range_of_the_same_generation()
    {
        SyncCheckpoint checkpoint = Synced(uidNext: 501, syncedMin: 101);

        Assert.Equal([101u, 500u], SyncPlanner.RemovalsForVanished(checkpoint, 7, [500, 100, 101, 501, 500]));
        Assert.Empty(SyncPlanner.RemovalsForVanished(checkpoint, 8, [200]));
        Assert.Empty(SyncPlanner.RemovalsForVanished(null, 7, [200]));
    }

    [Fact]
    public void Missing_copies_are_fetched_in_batches_of_at_most_1024_uids()
    {
        FolderRound round = Start(Synced(uidNext: 5001, modSeq: 900), Server(uidNext: 5001, modSeq: 950, count: 5000), QResync);
        uint[] changed = [.. Enumerable.Range(1, 2000).Select(uid => (uint)uid)];

        StepOutcome outcome = round.Apply(StepResult.Fetched(changed, complete: true), Local());

        Assert.Equal([1024, 976], outcome.Next.RemainingSteps.OfType<FetchSummariesStep>().Select(step => step.Uids!.Count));
    }

    [Fact]
    public void Qresync_without_a_usable_modseq_this_round_finds_deletions_with_the_presence_check()
    {
        FolderScanMemory memory = Quiet() with { LastShallowScanAt = Now - TimeSpan.FromMinutes(3) };

        FolderRound round = Start(Synced(modSeq: 900), Server(modSeq: null, count: 498), QResync, memory: memory, localCount: 500);

        Assert.Equal(["Flags ShallowScan 400 of 101:500", "Search 1:500"], Plan(round));
    }
}
