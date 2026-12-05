using MailDesk.Core.Accounts;
using MailDesk.Core.Sync;
using MailDesk.Integration.Tests.Mime;
using MailDesk.Integration.Tests.Sync;

namespace MailDesk.Integration.Tests.Sending.Transport;

/// <summary>
/// 寄送工作者回報的 SMTP 驗證失敗走同步執行者自己的路徑：帳號進入需要重新授權（或依錯誤需要設定），捨棄連線，
/// 直到使用者重新登入；不是驗證類的錯誤不改變帳號狀態。
/// </summary>
[Collection(nameof(ProcessWideMimeSettings))]
public sealed class OutgoingAuthenticationReportTests(DovecotFixture fixture)
{
    [Fact]
    public async Task A_reported_smtp_credential_rejection_makes_the_account_need_reauthorization_until_the_user_signs_in_again()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture);
        harness.StartActor();
        await harness.WaitForSyncedAsync();
        var rejected = new MailError(MailErrorReason.CredentialRejected, "535 5.7.8");

        harness.Actor!.OutgoingAuthenticationFailed(rejected);
        AccountSyncStatus blocked = await harness.WaitForAsync(status => status.State == AccountSyncState.NeedsReauthorization, "needs reauthorization");

        Assert.Equal(rejected, blocked.Error);
        harness.Actor.SettingsChanged();
        await harness.WaitForAsync(status => status.State == AccountSyncState.Synced && status.Account == harness.AccountId, "synced after signing in again");
    }

    [Fact]
    public async Task A_missing_secret_makes_the_account_need_setup_and_a_network_error_changes_nothing()
    {
        await using SyncHarness harness = await SyncHarness.CreateAsync(fixture);
        harness.StartActor();
        await harness.WaitForSyncedAsync();
        int published = harness.Statuses.Count;

        harness.Actor!.OutgoingAuthenticationFailed(new MailError(MailErrorReason.ConnectionLost, "SEND disconnected"));
        await harness.SyncNowAsync();
        Assert.DoesNotContain(harness.Statuses.Skip(published), status => status.State is AccountSyncState.NeedsReauthorization or AccountSyncState.NeedsSetup or AccountSyncState.NeedsAttention);

        harness.Actor.OutgoingAuthenticationFailed(new MailError(MailErrorReason.SecretMissing));
        AccountSyncStatus blocked = await harness.WaitForAsync(status => status.State == AccountSyncState.NeedsSetup, "needs setup");
        Assert.Equal(MailErrorReason.SecretMissing, blocked.Error?.Reason);
    }
}
