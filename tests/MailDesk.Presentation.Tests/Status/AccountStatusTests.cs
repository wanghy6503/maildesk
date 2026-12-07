using System.Collections;
using System.Globalization;
using System.Resources;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Status;
using MailDesk.Presentation.Tests.Commands;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.Status;

/// <summary>
/// 帳號狀態的文字、圖示與動作：投影產生的每一個資源鍵都要有文字（兩種語言），
/// 動作要對應到正確的命令或同步服務的呼叫。
/// </summary>
public sealed class AccountStatusTests
{
    private static readonly AccountId Account = new(1);

    public static TheoryData<AccountSyncState, MailErrorReason?> StateAndReason()
    {
        var data = new TheoryData<AccountSyncState, MailErrorReason?>();
        foreach (AccountSyncState state in Enum.GetValues<AccountSyncState>())
        {
            data.Add(state, null);
            foreach (MailErrorReason reason in Enum.GetValues<MailErrorReason>())
            {
                data.Add(state, reason);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(StateAndReason))]
    public void Every_state_and_error_reason_has_a_message_in_both_languages(AccountSyncState state, MailErrorReason? reason)
    {
        AccountStatusView view = AccountStatusProjection.Project(Status(state, reason));

        foreach (string culture in new[] { "zh-TW", "en-US" })
        {
            using var scope = new UiCultureScope(culture);

            Assert.False(string.IsNullOrWhiteSpace(AccountStatusText.Message(view)), $"{culture}: {view.MessageKey}");
        }
    }

    [Theory]
    [MemberData(nameof(StateAndReason))]
    public void Every_action_a_state_offers_has_a_label_in_both_languages(AccountSyncState state, MailErrorReason? reason)
    {
        AccountStatusView view = AccountStatusProjection.Project(Status(state, reason));

        foreach (string culture in new[] { "zh-TW", "en-US" })
        {
            using var scope = new UiCultureScope(culture);

            Assert.All(view.Actions, action => Assert.False(string.IsNullOrWhiteSpace(AccountStatusText.Item(action).Label)));
        }
    }

    [Fact]
    public void English_status_resources_have_exactly_the_same_keys_as_the_default_resources()
    {
        var resources = new ResourceManager(typeof(StatusStrings).FullName!, typeof(StatusStrings).Assembly);

        SortedSet<string> neutral = Keys(resources, CultureInfo.InvariantCulture);
        SortedSet<string> english = Keys(resources, CultureInfo.GetCultureInfo("en"));

        Assert.NotEmpty(neutral);
        Assert.Equal(neutral, english);
    }

    [Theory]
    [InlineData(AccountSyncState.Connecting, AccountStatusIcon.Syncing)]
    [InlineData(AccountSyncState.Syncing, AccountStatusIcon.Syncing)]
    [InlineData(AccountSyncState.Offline, AccountStatusIcon.Offline)]
    [InlineData(AccountSyncState.Disabled, AccountStatusIcon.Disabled)]
    [InlineData(AccountSyncState.NeedsSetup, AccountStatusIcon.NeedsAttention)]
    [InlineData(AccountSyncState.NeedsReauthorization, AccountStatusIcon.NeedsAttention)]
    [InlineData(AccountSyncState.NeedsAttention, AccountStatusIcon.NeedsAttention)]
    [InlineData(AccountSyncState.Synced, AccountStatusIcon.None)]
    [InlineData(AccountSyncState.RestoreHeld, AccountStatusIcon.NeedsAttention)]
    public void Each_state_maps_to_its_status_icon(AccountSyncState state, AccountStatusIcon expected) =>
        Assert.Equal(expected, AccountStatusText.Icon(state));

    [Theory]
    [InlineData(AccountAction.Enable, CommandIds.AccountEnable)]
    [InlineData(AccountAction.Reconfigure, CommandIds.AccountReconfigure)]
    [InlineData(AccountAction.SignInAgain, CommandIds.AccountSignInAgain)]
    [InlineData(AccountAction.ViewCertificate, CommandIds.AccountViewCertificate)]
    [InlineData(AccountAction.ShowHelp, CommandIds.AccountShowHelp)]
    public void Actions_that_are_not_handled_by_the_sync_service_are_commands(AccountAction action, string commandId) =>
        Assert.Equal(commandId, AccountStatusText.CommandId(action));

    [Fact]
    public void Retrying_and_syncing_now_go_straight_to_the_sync_service()
    {
        var sync = new FakeMailSyncService();
        using SyncStatusViewModel status = Mail.Sync(sync);
        sync.Publish(Account, AccountSyncState.Offline);

        status.For(Account).Execute(AccountAction.Retry);
        status.For(Account).Execute(AccountAction.SyncNow);

        Assert.Equal([Account], sync.RetryCalls);
        Assert.Equal([Account], sync.SyncNowCalls);
    }

    [Fact]
    public void Other_actions_name_the_account_and_ask_for_their_command()
    {
        var sync = new FakeMailSyncService();
        using SyncStatusViewModel status = Mail.Sync(sync);
        var requested = new List<string>();
        status.CommandRequested += (_, commandId) => requested.Add(commandId);
        sync.Publish(Account, AccountSyncState.Disabled);

        status.For(Account).Execute(AccountAction.Enable);

        Assert.Equal([CommandIds.AccountEnable], requested);
        Assert.Equal(Account, status.ActionAccount);
    }

    [Fact]
    public void Progress_is_the_processed_share_of_the_estimated_total()
    {
        Assert.Null(AccountStatusText.Progress(null));
        Assert.Null(AccountStatusText.Progress(Activity(processed: 10, estimatedTotal: null)));
        Assert.Equal(0.25, AccountStatusText.Progress(Activity(processed: 25, estimatedTotal: 100)));

        // 估計值可能在執行中縮小，進度不會超過 1
        Assert.Equal(1, AccountStatusText.Progress(Activity(processed: 120, estimatedTotal: 100)));
    }

    private static SyncActivity Activity(long processed, long? estimatedTotal) =>
        new(SyncActivityKind.SyncingFolder, SyncPass.Full, new FolderId(1), SyncStepPurpose.NewMessages, processed, estimatedTotal);

    private static AccountSyncStatus Status(AccountSyncState state, MailErrorReason? reason) => new()
    {
        Account = Account,
        State = state,
        Error = reason is { } value ? new MailError(value) : null,
    };

    private static SortedSet<string> Keys(ResourceManager resources, CultureInfo culture) =>
        [.. resources.GetResourceSet(culture, createIfNotExists: true, tryParents: false)!
            .Cast<DictionaryEntry>()
            .Select(entry => (string)entry.Key)];
}
