using System.Text;
using System.Text.RegularExpressions;
using MailDesk.Core.LocalArchive;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;
using MailDesk.Infrastructure.LocalArchive;
using MailDesk.Integration.Tests.Mime;
using MailDesk.ProtocolTesting.Proxy;
using MailKit;

namespace MailDesk.Integration.Tests.LocalArchive;

/// <summary>
/// 本機封存的上傳對 Dovecot：每封郵件以已讀、原本的時間附加一次，本機封存的郵件不變；APPEND 的回覆遺失之後以 Message-ID 核對、
/// 伺服器上恰好一份；明確失敗依次數重試再失敗，活動明細的重試之後完成；第二次上傳到同一個資料夾之前的檢查看得到已經上傳的郵件。
/// </summary>
[Collection(nameof(ProcessWideMimeSettings))]
public sealed partial class ArchiveUploadDovecotTests(DovecotFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Archived_messages_are_appended_once_as_read_with_their_original_date_and_stay_in_the_archive()
    {
        await using LocalArchiveHarness harness = await LocalArchiveHarness.CreateAsync(fixture);
        byte[] first = Eml("first@example.com", "First", new DateTimeOffset(2026, 3, 2, 8, 0, 0, TimeSpan.Zero));
        byte[] second = Eml("second@example.com", "Second", new DateTimeOffset(2026, 3, 3, 9, 30, 0, TimeSpan.FromHours(8)));
        IReadOnlyList<MessageId> archived = await harness.ImportAsync(second, first);
        await harness.StartAndSyncAsync();
        FolderId inbox = await harness.Sync.FolderAsync("INBOX");
        string before = await ArchiveStateAsync(harness);

        ArchiveUploadStarted started = (await harness.Uploads.UploadAsync(archived, inbox, Token))!;
        await harness.WaitForUploadsAsync(started.Request, "done");

        IReadOnlyList<ServerMessageCopy> server = await harness.ServerAsync();
        Assert.Equal(["first@example.com", "second@example.com"], server.Select(copy => copy.MessageId));
        Assert.Equal([first, second], server.Select(copy => copy.Bytes));
        Assert.All(server, copy => Assert.True(copy.Flags.HasFlag(MessageFlags.Seen), $"Flags: {copy.Flags}"));
        Assert.Equal(
            [new DateTimeOffset(2026, 3, 2, 8, 0, 0, TimeSpan.Zero), new DateTimeOffset(2026, 3, 3, 9, 30, 0, TimeSpan.FromHours(8))],
            server.Select(copy => copy.InternalDate!.Value));
        Assert.Equal(2, harness.Appends());
        Assert.Equal(
            server.Select(copy => (long)copy.Uid),
            await harness.Sync.QueryAsync<long>("SELECT result_uid FROM archive_upload WHERE request_id = @request ORDER BY id", new { request = started.Request }));

        // 上傳的副本由目的資料夾的同步寫入帳號；本機封存的郵件、旗標、原始內容與位置都沒有改變
        await harness.WaitUntilAsync(async () => await harness.Sync.MessageIdOfAsync("second@example.com") is not null, "the uploaded copies to be synced");
        Assert.Equal(before, await ArchiveStateAsync(harness));
        harness.Sync.AssertBareExpunges();
        await harness.Sync.AssertConsistentAsync();

        // 再上傳一次之前的檢查看得到已經上傳的郵件，介面以它警告
        Assert.Equal(new ArchiveUploadCheck(2, 2), await harness.Uploads.CheckAsync(archived, inbox, Token));
        Assert.DoesNotContain(await harness.Activity.GetBatchesAsync(Token), batch => batch.Batch < 0);
    }

    /// <param name="serverStoredIt">伺服器保存之後、回覆之前斷線；否則 APPEND 送達之前斷線。</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_lost_append_reply_is_checked_by_message_id_and_leaves_exactly_one_copy(bool serverStoredIt)
    {
        await using LocalArchiveHarness harness = await LocalArchiveHarness.CreateAsync(fixture);
        byte[] original = Eml("flaky@example.com", "Through a flaky network", new DateTimeOffset(2026, 3, 2, 8, 0, 0, TimeSpan.Zero));
        IReadOnlyList<MessageId> archived = await harness.ImportAsync(original);
        await harness.StartAndSyncAsync();
        ProxyRule cut = harness.Sync.Proxy.AddRule(new ProxyRule("APPEND", serverStoredIt ? ProxyAction.CutBeforeReply : ProxyAction.CutBeforeCommand));

        ArchiveUploadStarted started = (await harness.Uploads.UploadAsync(archived, await harness.Sync.FolderAsync("INBOX"), Token))!;
        await harness.WaitForUploadsAsync(started.Request, "done");

        Assert.True(cut.Fired.IsCompleted);
        ServerMessageCopy copy = Assert.Single(await harness.ServerAsync());
        Assert.Equal(original, copy.Bytes);

        // 伺服器保存了的那一份由核對找到，不再附加；沒有保存時核對沒有候選，才再附加一次
        Assert.Equal(serverStoredIt ? 1 : 2, harness.Appends());
        Assert.Contains(harness.Sync.Commands(), command => command.StartsWith("UID SEARCH", StringComparison.Ordinal) && command.Contains("HEADER Message-ID", StringComparison.Ordinal));
        Assert.Equal((long)copy.Uid, (await harness.Sync.QueryAsync<long>("SELECT result_uid FROM archive_upload WHERE request_id = @request", new { request = started.Request })).Single());
        harness.Sync.AssertBareExpunges();
    }

    [Fact]
    public async Task Explicit_append_failures_are_retried_three_times_then_fail_until_retried_from_the_activity()
    {
        await using LocalArchiveHarness harness = await LocalArchiveHarness.CreateAsync(fixture, withRewriter: true);
        IReadOnlyList<MessageId> archived = await harness.ImportAsync(Eml("refused@example.com", "Refused", new DateTimeOffset(2026, 3, 2, 8, 0, 0, TimeSpan.Zero)));
        await harness.StartAndSyncAsync();

        // 每次附加都被改寫成附加到不存在的資料夾：伺服器明確拒絕（NO [TRYCREATE]），確定沒有附加
        harness.Sync.Rewriter!.Rewrite(line => AppendToInbox().Replace(line, "$1 APPEND NoSuchFolder "));
        ArchiveUploadStarted started = (await harness.Uploads.UploadAsync(archived, await harness.Sync.FolderAsync("INBOX"), Token))!;
        await harness.WaitForUploadsAsync(started.Request, "failed", TimeSpan.FromSeconds(30));

        ActivityBatch failed = Assert.Single(await harness.Activity.GetBatchesAsync(Token), batch => batch.Batch == -started.Request);
        Assert.Equal((ActivityBatchState.Failed, "FolderMissing", true), (failed.State, failed.LastError?.Reason, failed.CanRetry));
        Assert.Equal(ArchiveUploads.ActivityAction, failed.Action);
        Assert.Equal(1 + ArchiveUploadRetry.MaxRetries, harness.Appends());
        Assert.Empty(await harness.ServerAsync());

        harness.Sync.Rewriter.Rewrite(null);
        await harness.Activity.RetryAsync(failed.Batch, Token);
        await harness.WaitForUploadsAsync(started.Request, "done");

        Assert.Equal("refused@example.com", Assert.Single(await harness.ServerAsync()).MessageId);
        Assert.DoesNotContain(await harness.Activity.GetBatchesAsync(Token), batch => batch.Batch == failed.Batch);
        harness.Sync.AssertBareExpunges();
    }

    /// <summary>規範形式（CRLF、7 位元、以換行結尾）的純文字郵件，伺服器保存的位元組因此與它完全相同。</summary>
    internal static byte[] Eml(string messageId, string subject, DateTimeOffset date) =>
        Encoding.ASCII.GetBytes(string.Join(
            "\r\n",
            "From: Alice <alice@example.com>",
            "To: Bob <bob@example.org>",
            $"Subject: {subject}",
            $"Date: {MimeKit.Utils.DateUtils.FormatDate(date)}",
            $"Message-ID: <{messageId}>",
            "MIME-Version: 1.0",
            "Content-Type: text/plain; charset=us-ascii",
            string.Empty,
            $"Body of {subject}.",
            string.Empty));

    /// <summary>本機封存的郵件、識別、旗標、原始內容與位置的快照；本機副本一律沒有 UID 與 UIDVALIDITY。</summary>
    internal static async Task<string> ArchiveStateAsync(LocalArchiveHarness harness)
    {
        List<(long Id, string Key, string Hash, long Download, long Folder, long Flags, long? Uid, long? Validity)> rows = await harness.Sync.QueryAsync<(long, string, string, long, long, long, long?, long?)>(
            """
            SELECT m.id, m.identity_key, m.raw_content_hash, m.download_state, p.folder_id, p.flags, p.uid, p.uid_validity
            FROM message m JOIN account a ON a.id = m.account_id JOIN placement p ON p.message_id = m.id
            WHERE a.kind = 'local_archive' ORDER BY m.id
            """);
        Assert.NotEmpty(rows);
        Assert.All(rows, row => Assert.Equal((null, null), (row.Uid, row.Validity)));
        return string.Join(Environment.NewLine, rows);
    }

    [GeneratedRegex(@"^(\S+) APPEND INBOX ", RegexOptions.CultureInvariant)]
    private static partial Regex AppendToInbox();
}
