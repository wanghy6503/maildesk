using MailDesk.Core.Compose;
using MailDesk.Integration.Tests.Mime;
using MailDesk.Integration.Tests.Sync;
using MailDesk.ProtocolTesting.Proxy;

namespace MailDesk.Integration.Tests.Drafts;

/// <summary>
/// 上傳中連線中斷：APPEND 送達之前斷線（伺服器沒有保存）與伺服器保存之後、回覆之前斷線（回覆遺失）。
/// 兩種情形在用戶端看來完全相同；重新連線之後以 Message-ID 與修訂核對，找到就繫結、找不到才重新附加，伺服器上不產生重複的副本。
/// </summary>
[Collection(nameof(ProcessWideMimeSettings))]
public sealed class DraftUploadFaultTests(DovecotFixture fixture)
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_connection_lost_around_the_append_is_reconciled_without_a_duplicate_copy(bool serverStoredIt)
    {
        await using DraftHarness harness = await DraftHarness.CreateAsync(fixture);
        await harness.StartAndSyncAsync();
        ProxyRule cut = harness.Sync.Proxy.AddRule(new ProxyRule("APPEND", serverStoredIt ? ProxyAction.CutBeforeReply : ProxyAction.CutBeforeCommand));

        DraftId draft = await harness.CreateDraftAsync("Through a flaky network", "Body");
        await cut.Fired.WaitAsync(SyncHarness.Timeout, Token);
        await harness.WaitForSyncedAsync(draft);

        ServerDraft only = Assert.Single(await harness.ServerAsync());
        Assert.Equal((await harness.RowAsync(draft)).Revision, only.Revision);
        Assert.Equal((long)only.Uid, (await harness.RowAsync(draft)).Record!.Uid);
        IReadOnlyList<string> commands = harness.Sync.Commands();
        Assert.Equal(serverStoredIt ? 1 : 2, commands.Count(c => c.StartsWith("APPEND ", StringComparison.Ordinal)));
        Assert.Contains(commands, c => c.StartsWith("UID SEARCH", StringComparison.Ordinal) && c.Contains("HEADER Message-ID", StringComparison.Ordinal));

        // 伺服器保存了的那一份由 ENVELOPE 與修訂的標頭核對後繫結；沒有保存時搜尋沒有候選，直接重新附加
        Assert.Equal(serverStoredIt, commands.Any(c => c.StartsWith("UID FETCH", StringComparison.Ordinal) && c.Contains("ENVELOPE", StringComparison.Ordinal) && c.Contains("X-MAILDESK-DRAFT-REVISION", StringComparison.OrdinalIgnoreCase)));
        harness.Sync.AssertBareExpunges();
    }
}
