using MailDesk.Core.Sync;
using static MailDesk.Core.Tests.Sync.SyncTestKit;

namespace MailDesk.Core.Tests.Sync;

/// <summary>同步規劃：一個資料夾這一輪的步驟與順序。</summary>
public sealed class SyncPlannerPlanTests
{
    [Fact]
    public void First_sync_resets_to_an_empty_synced_range_at_the_server_uidnext_and_backfills_750_uids()
    {
        FolderRound round = Start(null, Server(uidNext: 2001, modSeq: 900), QResync, localCount: 0);

        Assert.Equal(["Reset V7 [2001,2001) M900", "Summaries Backfill 1251:2000"], Plan(round));
        Assert.False(((ResetGenerationStep)round.Current!).RemoveAllCopies);
    }

    [Fact]
    public void First_sync_of_an_empty_folder_completes_the_backfill_and_records_verification_without_the_network()
    {
        FolderRound round = Start(null, Server(uidNext: 1, count: 0), Plain, localCount: 0);

        Assert.Equal(["Reset V7 [1,1) M-", "RecordVerification"], Plan(round));
        Assert.DoesNotContain(round.RemainingSteps, step => step.RequiresOpenFolder);
    }

    [Fact]
    public void A_changed_uidvalidity_resets_the_generation_and_removes_copies_of_other_generations()
    {
        FolderRound round = Start(Synced(uidValidity: 7), Server(uidValidity: 8, uidNext: 40, count: 39), Plain);

        var reset = (ResetGenerationStep)round.Current!;
        Assert.Equal("Reset V8 [40,40) M-", Describe(reset));
        Assert.False(reset.RemoveAllCopies);
        Assert.Null(reset.NewCheckpoint.VerifiedAt);
    }

    [Fact]
    public void A_reported_uidnext_below_the_checkpoint_resets_the_same_generation_and_removes_every_copy()
    {
        FolderRound round = Start(Synced(uidNext: 600), Server(uidNext: 500), Plain);

        var reset = (ResetGenerationStep)round.Current!;
        Assert.True(reset.RemoveAllCopies);
        Assert.Equal("Reset V7 [500,500) M- all", Describe(reset));
    }

    [Fact]
    public void An_estimated_uidnext_below_the_checkpoint_is_not_a_generation_change()
    {
        FolderRound round = Start(Synced(uidNext: 600), Server(uidNext: 500, estimated: true), Plain, memory: Quiet());

        Assert.DoesNotContain(round.RemainingSteps, step => step is ResetGenerationStep);
    }

    [Fact]
    public void A_server_modseq_of_zero_reaches_the_planner_as_null_and_is_not_stored_as_a_baseline()
    {
        FolderRound round = Start(null, Server(uidNext: 10, modSeq: null, count: 9), CondStore, localCount: 0);

        Assert.Null(((ResetGenerationStep)round.Current!).NewCheckpoint.HighestModSeq);
    }

    [Theory]
    [InlineData("qresync")]
    [InlineData("condstore")]
    [InlineData("plain")]
    public void An_unchanged_folder_with_nothing_due_has_no_steps_and_is_not_opened(string kind)
    {
        ServerCapabilities capabilities = kind switch
        {
            "qresync" => QResync,
            "condstore" => CondStore,
            _ => Plain,
        };
        ulong? modSeq = kind == "plain" ? null : 900;

        FolderRound round = Start(Synced(modSeq: modSeq), Server(modSeq: modSeq), capabilities, memory: Quiet());

        Assert.Null(round.Current);
        Assert.True(round.IsFinished);
        Assert.True(round.CoreStepsCompleted);
        Assert.False(round.HasMoreWork);
    }

    [Fact]
    public void Qresync_fetches_changed_flags_with_vanished_over_the_synced_range_then_advances_to_the_round_start_modseq()
    {
        FolderRound round = Start(Synced(modSeq: 900), Server(modSeq: 950), QResync);

        Assert.Equal(["Flags Changes 1:500 since 900 vanished", "Advance 950"], Plan(round));
        Assert.Equal(SyncWritePriority.Sync, round.Current!.Priority);
    }

    [Fact]
    public void Condstore_only_fetches_changed_flags_without_vanished_and_finds_deletions_by_comparing_counts()
    {
        FolderRound round = Start(Synced(modSeq: 900), Server(modSeq: 950, count: 498), CondStore, localCount: 500);

        Assert.Equal(["Flags Changes 1:500 since 900", "Search 1:500", "Advance 950"], Plan(round));
    }

    [Fact]
    public void Equal_counts_after_backfill_mean_no_deletions_because_new_mail_always_gets_a_uid_above_uidnext()
    {
        FolderRound round = Start(Synced(modSeq: 900), Server(modSeq: 950, count: 500), CondStore, localCount: 500);

        Assert.Equal(["Flags Changes 1:500 since 900", "Advance 950"], Plan(round));
    }

    [Fact]
    public void With_new_mail_the_count_is_compared_after_the_new_mail_is_written()
    {
        FolderRound round = Start(Synced(modSeq: 900), Server(uidNext: 601, modSeq: 950, count: 590), CondStore, localCount: 500);

        Assert.Equal(["Flags Changes 1:500 since 900", "Summaries NewMessages 501:600", "Compare 590 1:600", "Advance 950"], Plan(round));
    }

    [Fact]
    public void Before_backfill_completes_presence_is_counted_with_esearch_every_ten_minutes()
    {
        var capabilities = new ServerCapabilities { CondStore = true, ESearch = true };
        FolderScanMemory due = Quiet() with { LastPresenceCheckAt = Now - TimeSpan.FromMinutes(11) };
        FolderScanMemory notDue = Quiet() with { LastPresenceCheckAt = Now - TimeSpan.FromMinutes(9) };

        FolderRound counted = Start(Synced(syncedMin: 101, modSeq: 900), Server(modSeq: 900), capabilities, memory: due);
        FolderRound skipped = Start(Synced(syncedMin: 101, modSeq: 900), Server(modSeq: 900), capabilities, memory: notDue);

        Assert.Equal(["Count 101:500", "Summaries Backfill 1:100"], Plan(counted));
        Assert.Equal(["Summaries Backfill 1:100"], Plan(skipped));
    }

    [Fact]
    public void Before_backfill_completes_without_esearch_the_existing_uids_are_searched_directly()
    {
        FolderScanMemory due = Quiet() with { LastPresenceCheckAt = null };

        FolderRound round = Start(Synced(syncedMin: 101, modSeq: 900), Server(modSeq: 900), CondStore, memory: due);

        Assert.Equal(["Search 101:500", "Summaries Backfill 1:100"], Plan(round));
    }

    [Fact]
    public void Uid_search_ranges_are_at_most_ten_thousand_uids_from_the_top()
    {
        FolderRound round = Start(Synced(uidNext: 25001, modSeq: 900), Server(uidNext: 25001, modSeq: 900, count: 1), CondStore, localCount: 2);

        Assert.Equal(["Search 15001:25000", "Search 5001:15000", "Search 1:5000"], Plan(round));
    }

    [Fact]
    public void Without_condstore_the_shallow_scan_fetches_the_newest_400_local_copies_when_two_minutes_have_passed()
    {
        FolderScanMemory due = Quiet() with { LastShallowScanAt = Now - TimeSpan.FromMinutes(2) - TimeSpan.FromSeconds(1) };
        FolderScanMemory notDue = Quiet() with { LastShallowScanAt = Now - TimeSpan.FromMinutes(2) };

        Assert.Equal(["Flags ShallowScan 400 of 101:500"], Plan(Start(Synced(), Server(), Plain, memory: due)));
        Assert.Empty(Plan(Start(Synced(), Server(), Plain, memory: notDue)));
        Assert.Equal(SyncWritePriority.Background, Start(Synced(), Server(), Plain, memory: due).Current!.Priority);
    }

    [Fact]
    public void Without_condstore_the_deep_scan_covers_the_synced_range_from_the_top_in_batches_when_counts_changed_after_ten_minutes()
    {
        FolderScanMemory memory = Quiet(count: 2999) with { LastDeepScanAt = Now - TimeSpan.FromMinutes(11) };

        FolderRound round = Start(Synced(uidNext: 3001), Server(uidNext: 3001, count: 3000), Plain, memory: memory);

        Assert.Equal(["Flags DeepScan 1977:3000", "Flags DeepScan 953:1976", "Flags DeepScan 1:952"], Plan(round));
    }

    [Fact]
    public void In_a_folder_with_sparse_uids_the_shallow_scan_still_covers_the_newest_400_local_copies()
    {
        // 郵件大多被封存或搬走：每 200 個 UID 才剩一封。以數值範圍取最大的 400 個 UID 只會涵蓋 2 封
        uint[] local = [.. Enumerable.Range(0, 500).Select(i => 100_000u - (uint)(i * 200))];
        FolderScanMemory memory = Quiet() with { LastShallowScanAt = Now - TimeSpan.FromMinutes(3) };

        FolderRound round = Start(Synced(uidNext: 100_001), Server(uidNext: 100_001), Plain, memory: memory, localCount: 500, newest: local[..400]);

        Assert.Equal(["Flags ShallowScan 400 of 20200:100000"], Plan(round));
        Assert.Equal(local[..400].Order(), ScannedUids(round, SyncStepPurpose.ShallowScan));
    }

    [Fact]
    public void The_newest_copies_are_fetched_from_the_highest_in_batches_within_the_message_limit()
    {
        uint[] local = [.. Enumerable.Range(0, 400).Select(i => 50_000u - (uint)(i * 7))];
        var capabilities = new ServerCapabilities { MessageLimit = 300 };
        FolderScanMemory memory = Quiet(count: 400) with { LastShallowScanAt = null };

        FolderRound round = Start(Synced(uidNext: 50_001), Server(uidNext: 50_001, count: 400), capabilities, memory: memory, localCount: 400, newest: local);

        FetchFlagsStep[] steps = [.. round.RemainingSteps.OfType<FetchFlagsStep>()];
        Assert.Equal([300, 100], steps.Select(step => step.Uids!.Count));
        Assert.Equal(local[..300].Order(), steps[0].Uids!);
        Assert.Equal(local[300..].Order(), steps[1].Uids!);
    }

    [Fact]
    public void Quick_sync_in_a_sparse_folder_scans_the_newest_100_local_copies()
    {
        uint[] local = [.. Enumerable.Range(0, 400).Select(i => 90_000u - (uint)(i * 150))];

        FolderRound round = Start(Synced(uidNext: 90_001), Server(uidNext: 90_001, count: 400), Plain, SyncPass.Quick, Quiet(count: 400), localCount: 400, newest: local);

        Assert.Equal(local[..100].Order(), ScannedUids(round, SyncStepPurpose.QuickScan));
    }

    [Fact]
    public void Newest_local_uids_that_disagree_with_the_checkpoint_or_the_local_count_are_rejected()
    {
        Assert.Throws<ArgumentException>(() => Start(Synced(), Server(count: 500), Plain, localCount: 500, newest: [500, 499]));
        Assert.Throws<ArgumentException>(() => Start(Synced(), Server(count: 2), Plain, localCount: 2, newest: [501, 500]));
        Assert.Throws<ArgumentException>(() => Start(Synced(), Server(count: 2), Plain, localCount: 2, newest: [500, 500]));
        Assert.Throws<ArgumentException>(() => Start(null, Server(count: 0), Plain, localCount: 0, newest: [1]));
    }

    [Fact]
    public void The_deep_scan_waits_for_a_count_change_and_otherwise_the_shallow_scan_runs()
    {
        FolderScanMemory memory = Quiet() with { LastDeepScanAt = Now - TimeSpan.FromMinutes(11), LastShallowScanAt = null };

        FolderRound round = Start(Synced(), Server(count: 500, unseen: 0), Plain, memory: memory);

        Assert.Equal(["Flags ShallowScan 400 of 101:500"], Plan(round));
    }

    [Fact]
    public void After_a_restart_the_first_deep_scan_comes_ten_minutes_later()
    {
        FolderScanMemory early = FolderScanMemory.AfterStart(Now - TimeSpan.FromMinutes(9));
        FolderScanMemory late = FolderScanMemory.AfterStart(Now - TimeSpan.FromMinutes(11));

        Assert.Equal(["Flags ShallowScan 400 of 101:500"], Plan(Start(Synced(), Server(), Plain, memory: early)));
        Assert.Equal(["Flags DeepScan 1:500"], Plan(Start(Synced(), Server(), Plain, memory: late)));
    }

    [Fact]
    public void A_server_modseq_below_the_baseline_discards_it_schedules_verification_and_rebuilds_it_with_a_full_scan()
    {
        FolderRound round = Start(Synced(modSeq: 900), Server(modSeq: 800), CondStore);

        Assert.Equal(
            ["DiscardModSeq", "Flags BaselineScan 1:500", "Advance 800", "Flags Verification 1:500", "RecordVerification"],
            Plan(round));
    }

    [Fact]
    public void A_server_reporting_no_modseq_keeps_the_baseline_and_uses_the_scans_for_this_round()
    {
        FolderScanMemory memory = Quiet() with { LastShallowScanAt = null };

        FolderRound round = Start(Synced(modSeq: 900), Server(modSeq: null), CondStore, memory: memory);

        Assert.Equal(["Flags ShallowScan 400 of 101:500"], Plan(round));
    }

    [Fact]
    public void Without_a_baseline_a_full_round_scans_the_whole_synced_range_before_establishing_one()
    {
        FolderRound round = Start(Synced(uidNext: 2001, modSeq: null), Server(uidNext: 2001, modSeq: 950), QResync);

        Assert.Equal(["Flags BaselineScan 977:2000", "Flags BaselineScan 1:976", "Advance 950"], Plan(round));
    }

    [Fact]
    public void With_an_empty_synced_range_the_baseline_is_established_at_once()
    {
        FolderRound round = Start(Synced(uidNext: 501, syncedMin: 501, modSeq: null), Server(modSeq: 950, count: 0), QResync, localCount: 0);

        Assert.Equal(["Advance 950", "Summaries Backfill 1:500"], Plan(round));
    }

    [Fact]
    public void New_mail_is_fetched_in_ascending_batches_of_1024()
    {
        FolderRound round = Start(Synced(modSeq: 900), Server(uidNext: 3001, modSeq: 900, count: 3000), QResync);

        Assert.Equal(["Summaries NewMessages 501:1524", "Summaries NewMessages 1525:2548", "Summaries NewMessages 2549:3000"], Plan(round));
    }

    [Fact]
    public void An_estimated_uidnext_extends_the_new_mail_range_to_the_highest_local_copy()
    {
        FolderRound round = Start(Synced(modSeq: 900), Server(uidNext: 521, estimated: true, modSeq: 900, count: 520), QResync, highestLocalUid: 530);

        Assert.Equal(["Summaries NewMessages 501:530"], Plan(round));
    }

    [Fact]
    public void Backfill_takes_one_segment_per_full_round_750_first_and_1024_after()
    {
        Assert.Equal(["Summaries Backfill 1251:2000"], Plan(Start(Synced(uidNext: 2001, syncedMin: 2001), Server(uidNext: 2001), Plain, localCount: 0)));
        Assert.Equal("Summaries Backfill 227:1250", Plan(Start(Synced(uidNext: 2001, syncedMin: 1251), Server(uidNext: 2001), Plain))[^1]);
        Assert.Equal("Summaries Backfill 1:99", Plan(Start(Synced(uidNext: 2001, syncedMin: 100), Server(uidNext: 2001), Plain))[^1]);
    }

    [Fact]
    public void Verification_runs_every_24_hours_and_only_after_backfill_completed()
    {
        FolderRound due = Start(Synced(verifiedAt: Now - TimeSpan.FromHours(25)), Server(), Plain, memory: Quiet());
        FolderRound recent = Start(Synced(verifiedAt: Now - TimeSpan.FromHours(23)), Server(), Plain, memory: Quiet());
        FolderRound backfilling = Start(Synced(syncedMin: 101, verified: false), Server(), Plain, memory: Quiet());

        Assert.Equal(["Flags Verification 1:500", "RecordVerification"], Plan(due));
        Assert.Empty(Plan(recent));
        Assert.Equal(["Summaries Backfill 1:100"], Plan(backfilling));
    }

    [Fact]
    public void Every_range_respects_the_message_limit()
    {
        var capabilities = new ServerCapabilities { CondStore = true, ESearch = true, MessageLimit = 300 };
        FolderScanMemory memory = Quiet() with { LastPresenceCheckAt = null };

        string[] plan = Plan(Start(Synced(uidNext: 1001, syncedMin: 401, modSeq: 900), Server(uidNext: 1401, modSeq: 950, count: 900), capabilities, memory: memory));

        Assert.Equal(
            [
                "Flags Changes 701:1000 since 900", "Flags Changes 401:700 since 900",
                "Summaries NewMessages 1001:1300", "Summaries NewMessages 1301:1400",
                "Count 701:1000", "Count 401:700",
                "Advance 950",
                "Summaries Backfill 101:400",
            ],
            plan);
    }

    [Fact]
    public void Quick_sync_only_checks_the_generation_the_synced_range_and_new_mail()
    {
        FolderScanMemory memory = Quiet() with { LastShallowScanAt = null, LastPresenceCheckAt = null };

        string[] plain = Plan(Start(Synced(syncedMin: 101, verified: false), Server(uidNext: 511, count: 1), Plain, SyncPass.Quick, memory, localCount: 400));
        string[] qresync = Plan(Start(Synced(modSeq: 900), Server(uidNext: 511, modSeq: 950), QResync, SyncPass.Quick, memory));

        Assert.Equal(["Flags QuickScan 100 of 401:500", "Summaries NewMessages 501:510"], plain);
        Assert.Equal(["Flags Changes 1:500 since 900 vanished", "Summaries NewMessages 501:510", "Advance 950"], qresync);
        Assert.All(Start(Synced(), Server(uidNext: 511, count: 1), Plain, SyncPass.Quick, memory).RemainingSteps, step => Assert.Equal(SyncWritePriority.Sync, step.Priority));
    }

    [Fact]
    public void Ranges_are_explicit_and_never_reach_beyond_the_server_uidnext()
    {
        FolderRound round = Start(Synced(modSeq: 900), Server(uidNext: 3001, modSeq: 950, count: 1), CondStore, localCount: 2);

        foreach (SyncStep step in round.RemainingSteps)
        {
            UidRange? range = step switch
            {
                FetchFlagsStep flags => flags.Range,
                FetchSummariesStep summaries => summaries.Range,
                SearchUidsStep search => search.Range,
                CountUidsStep count => count.Range,
                _ => null,
            };
            Assert.True(range is null || (range.Value.First >= 1 && range.Value.Last <= 3000), Describe(step));
        }
    }

    [Fact]
    public void A_full_round_writes_changes_new_mail_and_presence_at_sync_priority_and_scans_backfill_and_verification_in_the_background()
    {
        FolderScanMemory memory = Quiet() with { LastShallowScanAt = null, LastPresenceCheckAt = null };
        FolderRound round = Start(Synced(syncedMin: 101, verified: false), Server(uidNext: 511, count: 600), Plain, memory: memory);

        Assert.Equal(
            ["Flags ShallowScan 400 of 101:500 Background", "Summaries NewMessages 501:510 Sync", "Search 101:500 Sync", "Summaries Backfill 1:100 Background"],
            round.RemainingSteps.Select(step => $"{Describe(step)} {step.Priority}"));
        Assert.Equal(
            SyncWritePriority.Background,
            Start(Synced(verifiedAt: Now - TimeSpan.FromHours(25)), Server(), Plain, memory: Quiet()).Current!.Priority);
    }

    [Fact]
    public void Without_qresync_or_condstore_new_mail_deletions_and_flag_changes_are_all_captured()
    {
        // 伺服器：UID 1 ~ 500 中刪除了 7，旗標改變的郵件在最新的 400 個 UID 內，另有新郵件 501、502
        FolderScanMemory memory = Quiet() with { LastShallowScanAt = null };
        FolderRound round = Start(Synced(), Server(uidNext: 503, count: 501), Plain, memory: memory, localCount: 500);
        uint[] existing = [.. Enumerable.Range(1, 500).Select(uid => (uint)uid).Where(uid => uid != 7)];
        uint[] local = [.. Enumerable.Range(1, 500).Select(uid => (uint)uid)];

        StepOutcome scan = round.Apply(StepResult.Fetched([.. existing.Where(uid => uid > 100)], complete: true), Local([.. local.Where(uid => uid > 100)]));
        Assert.Empty(scan.RemovedUids);
        StepOutcome newMail = scan.Next.Apply(StepResult.Fetched([501, 502], complete: true), Local());
        Assert.Equal(503u, newMail.Checkpoint.UidNext);
        StepOutcome compare = newMail.Next.Apply(StepResult.Done, LocalCopies.Counted(502));
        Assert.Equal(["Search 1:502"], Plan(compare.Next));
        StepOutcome search = compare.Next.Apply(StepResult.Searched([.. existing, 501, 502], complete: true), Local([.. local, 501, 502]));

        Assert.Equal([7u], search.RemovedUids);
        Assert.True(search.Next.IsFinished);
        Assert.True(search.Next.CoreStepsCompleted);
    }
}
