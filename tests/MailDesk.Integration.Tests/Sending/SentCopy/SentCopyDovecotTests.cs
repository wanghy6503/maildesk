using System.Globalization;
using System.Text.RegularExpressions;
using MailDesk.Core.Sending;
using MailDesk.Integration.Tests.Mime;
using MailDesk.Integration.Tests.Sync;
using MailDesk.ProtocolTesting.Proxy;
using MailKit;

namespace MailDesk.Integration.Tests.Sending.SentCopy;

/// <summary>
/// 寄件副本對 Dovecot：伺服器接受郵件 30 秒之後先核對、沒有才附加快照（逐位元組相同、已讀）；伺服器已經自動保存時不附加；
/// APPEND 的回覆遺失之後以 Message-ID 核對、不重複附加；明確失敗依次數重試再失敗、重試副本之後完成；
/// 晚到的重複副本只刪除自己附加的那一份。每一種情形 SMTP 伺服器都只收到一封，寄件備份最後恰好一份，沒有一般 EXPUNGE。
/// </summary>
[Collection(nameof(ProcessWideMimeSettings))]
public sealed partial class SentCopyDovecotTests(DovecotFixture fixture)
{
    [Fact]
    public async Task An_accepted_message_is_checked_after_thirty_seconds_and_its_snapshot_is_appended_once()
    {
        await using SentCopyHarness harness = await SentCopyHarness.CreateAsync(fixture);
        await harness.StartAndSyncAsync();

        SentCopyHarness.Frozen sent = await harness.SendAsync("季度報告");

        // 接受之後 30 秒內不碰寄件備份
        harness.Clock.Advance(TimeSpan.FromSeconds(25));
        await harness.SyncNowAsync();
        Assert.Equal(SentCopyState.Pending, (await harness.EntryAsync(sent.Submission)).Copy.State);
        Assert.Equal(0, harness.Appends());

        await harness.WaitForCopyAsync(sent.Submission, SentCopyState.Done);

        ServerCopy copy = Assert.Single(await harness.ServerAsync());
        Assert.Equal(sent.MessageId, copy.MessageId);
        Assert.Equal(sent.Snapshot, copy.Bytes);
        Assert.True(copy.Flags.HasFlag(MessageFlags.Seen), $"Flags: {copy.Flags}");
        Assert.Equal((long)copy.Uid, await harness.CopyUidAsync(sent.Submission));
        Assert.Equal(1, harness.Appends());
        Assert.Contains(harness.Sync.Commands(), command => command.StartsWith("UID SEARCH", StringComparison.Ordinal) && command.Contains("HEADER Message-ID", StringComparison.Ordinal));
        Assert.Single(harness.Smtp.Messages);
        Assert.Equal(SubmissionState.Accepted, (await harness.EntryAsync(sent.Submission)).State);
        harness.Sync.AssertBareExpunges();
        await harness.SyncNowAsync();
        await harness.Sync.AssertConsistentAsync();
    }

    [Fact]
    public async Task A_copy_the_server_saved_by_itself_is_found_and_nothing_is_appended()
    {
        await using SentCopyHarness harness = await SentCopyHarness.CreateAsync(fixture);
        await harness.StartAndSyncAsync();
        SentCopyHarness.Frozen sent = await harness.SendAsync("Saved by the server");

        // 像 Microsoft 的伺服器：寄出後自己在寄件備份放一份
        uint saved = await harness.AppendAsOtherClientAsync("Sent", sent.MessageId, "Saved by the server", sent.Snapshot);
        await harness.WaitForCopyAsync(sent.Submission, SentCopyState.Done);

        Assert.Equal(saved, Assert.Single(await harness.ServerAsync()).Uid);
        Assert.Equal((long)saved, await harness.CopyUidAsync(sent.Submission));
        Assert.Equal(0, harness.Appends());
        Assert.Single(harness.Smtp.Messages);
        harness.Sync.AssertBareExpunges();
    }

    /// <param name="serverStoredIt">伺服器保存之後、回覆之前斷線；否則 APPEND 送達之前斷線。</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_lost_append_reply_is_checked_after_reconnecting_and_leaves_exactly_one_copy(bool serverStoredIt)
    {
        await using SentCopyHarness harness = await SentCopyHarness.CreateAsync(fixture);
        await harness.StartAndSyncAsync();
        ProxyRule cut = harness.Sync.Proxy.AddRule(new ProxyRule("APPEND", serverStoredIt ? ProxyAction.CutBeforeReply : ProxyAction.CutBeforeCommand));
        SentCopyHarness.Frozen sent = await harness.SendAsync("Through a flaky network");

        await harness.WaitForCopyAsync(sent.Submission, SentCopyState.Done);

        Assert.True(cut.Fired.IsCompleted);
        ServerCopy copy = Assert.Single(await harness.ServerAsync());
        Assert.Equal(sent.Snapshot, copy.Bytes);
        Assert.Equal((long)copy.Uid, await harness.CopyUidAsync(sent.Submission));

        // 伺服器保存了的那一份由核對找到，不再附加；沒有保存時核對沒有候選，才再附加一次
        Assert.Equal(serverStoredIt ? 1 : 2, harness.Appends());
        Assert.Single(harness.Smtp.Messages);
        Assert.Equal(SubmissionState.Accepted, (await harness.EntryAsync(sent.Submission)).State);
        harness.Sync.AssertBareExpunges();
    }

    [Fact]
    public async Task Explicit_append_failures_are_retried_three_times_then_fail_until_the_copy_is_retried()
    {
        await using SentCopyHarness harness = await SentCopyHarness.CreateAsync(fixture, withRewriter: true);
        await harness.StartAndSyncAsync();

        // 每次附加都被改寫成附加到不存在的資料夾：伺服器明確拒絕（NO [TRYCREATE]），確定沒有附加
        harness.Sync.Rewriter!.Rewrite(line => AppendToSent().Replace(line, "$1 APPEND NoSuchFolder "));
        SentCopyHarness.Frozen sent = await harness.SendAsync("Quota exceeded");

        await harness.WaitForCopyAsync(sent.Submission, SentCopyState.Failed, TimeSpan.FromSeconds(30));

        OutboxEntry failed = await harness.EntryAsync(sent.Submission);
        Assert.Equal(SubmissionState.Accepted, failed.State);
        Assert.Equal([SubmissionAction.RetryCopy], failed.Actions);
        Assert.Equal("FolderMissing", failed.Copy.LastError?.Reason);
        Assert.Equal(1 + SentCopyRules.MaxRetries, harness.Appends());
        Assert.Empty(await harness.ServerAsync());

        harness.Sync.Rewriter.Rewrite(null);
        Assert.Equal(new SubmissionCommandResult(SubmissionCommandStatus.Completed, SubmissionState.Accepted), await harness.Commands.RetryCopyAsync(sent.Submission, TestContext.Current.CancellationToken));
        await harness.WaitForCopyAsync(sent.Submission, SentCopyState.Done);

        Assert.Equal(sent.MessageId, Assert.Single(await harness.ServerAsync()).MessageId);
        Assert.Single(harness.Smtp.Messages);
        harness.Sync.AssertBareExpunges();
    }

    [Fact]
    public async Task A_late_duplicate_saved_by_the_server_within_ten_minutes_removes_only_our_own_copy()
    {
        await using SentCopyHarness harness = await SentCopyHarness.CreateAsync(fixture);
        await harness.StartAndSyncAsync();
        SentCopyHarness.Frozen sent = await harness.SendAsync("Saved late");
        await harness.WaitForCopyAsync(sent.Submission, SentCopyState.Done);
        uint own = (uint)(await harness.CopyUidAsync(sent.Submission))!.Value;

        // 伺服器在核對之後才自動保存了一份
        harness.Clock.Advance(TimeSpan.FromMinutes(3));
        uint late = await harness.AppendAsOtherClientAsync("Sent", sent.MessageId, "Saved late", sent.Snapshot);
        await harness.SyncNowAsync();
        await harness.WaitUntilAsync(async () => await harness.CopyUidAsync(sent.Submission) == late, "the copy to point to the server's copy", TimeSpan.FromSeconds(1));

        Assert.Equal(late, Assert.Single(await harness.ServerAsync()).Uid);
        IReadOnlyList<string> commands = harness.Sync.Commands();
        Assert.Contains($"UID STORE {own.ToString(CultureInfo.InvariantCulture)} +FLAGS.SILENT (\\Deleted)", commands);
        Assert.Contains($"UID EXPUNGE {own.ToString(CultureInfo.InvariantCulture)}", commands);
        Assert.DoesNotContain(commands, command => command.Contains(late.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal) && command.StartsWith("UID STORE", StringComparison.Ordinal));
        Assert.Single(harness.Smtp.Messages);
        harness.Sync.AssertBareExpunges();
        await harness.SyncNowAsync();
        await harness.Sync.AssertConsistentAsync();
    }

    [Fact]
    public async Task A_duplicate_that_appears_after_ten_minutes_is_kept()
    {
        await using SentCopyHarness harness = await SentCopyHarness.CreateAsync(fixture);
        await harness.StartAndSyncAsync();
        SentCopyHarness.Frozen sent = await harness.SendAsync("Saved much later");
        await harness.WaitForCopyAsync(sent.Submission, SentCopyState.Done);
        long? own = await harness.CopyUidAsync(sent.Submission);

        harness.Clock.Advance(SentCopyRules.DuplicateWindow + TimeSpan.FromSeconds(1));
        await harness.AppendAsOtherClientAsync("Sent", sent.MessageId, "Saved much later", sent.Snapshot);
        await harness.SyncNowAsync();
        await harness.SyncNowAsync();

        Assert.Equal(2, (await harness.ServerAsync()).Count);
        Assert.Equal(own, await harness.CopyUidAsync(sent.Submission));
        Assert.DoesNotContain(harness.Sync.Commands(), command => command.StartsWith("UID EXPUNGE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Without_uidplus_a_late_duplicate_is_kept_because_only_our_copy_could_not_be_expunged()
    {
        await using SentCopyHarness harness = await SentCopyHarness.CreateAsync(fixture, hideCapabilities: ["UIDPLUS"]);
        await harness.StartAndSyncAsync();
        SentCopyHarness.Frozen sent = await harness.SendAsync("No UIDPLUS");
        await harness.WaitForCopyAsync(sent.Submission, SentCopyState.Done);

        await harness.AppendAsOtherClientAsync("Sent", sent.MessageId, "No UIDPLUS", sent.Snapshot);
        await harness.SyncNowAsync();
        await harness.SyncNowAsync();

        Assert.Equal(2, (await harness.ServerAsync()).Count);
        Assert.DoesNotContain(harness.Sync.Commands(), command => command.Contains("EXPUNGE", StringComparison.OrdinalIgnoreCase));
    }

    [GeneratedRegex(@"^(\S+) APPEND Sent ", RegexOptions.CultureInvariant)]
    private static partial Regex AppendToSent();
}
