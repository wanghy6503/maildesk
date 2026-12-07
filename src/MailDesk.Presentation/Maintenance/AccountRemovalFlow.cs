using System.Globalization;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Maintenance;
using MailDesk.Core.Operations;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Maintenance;

/// <summary>移除帳號的流程的結果。</summary>
public enum AccountRemovalOutcome
{
    /// <summary>帳號已移除。</summary>
    Removed,

    /// <summary>使用者在確認時取消（或沒有可以顯示確認的視窗），沒有任何改變。</summary>
    Cancelled,

    /// <summary>帳號已經不存在，沒有任何改變。</summary>
    NotFound,

    /// <summary>非預期的失敗；已經交給失敗的處理常式記錄。</summary>
    Failed,
}

/// <summary>移除帳號的確認畫面：標題、說明，以及列出受影響項目的一行一行文字。</summary>
public static class AccountRemovalConfirmation
{
    /// <summary>
    /// 受影響的項目，每項一行：編輯中的草稿、待寄（有排程中的時附上數量）、本機排程、規則與 AI 的設定（啟用或授權了才列出）；
    /// 本機封存帳號只有它的郵件數（它沒有草稿、寄件與規則）。數量為 0 的項目不列出。
    /// </summary>
    public static IReadOnlyList<string> Items(AccountRemovalImpact impact)
    {
        ArgumentNullException.ThrowIfNull(impact);
        var items = new List<string>();
        if (impact.IsLocalArchive)
        {
            items.Add(MaintenanceStrings.Format("Remove.Item.LocalArchiveMessages", Number(impact.LocalArchiveMessages)));
        }

        if (impact.Drafts > 0)
        {
            items.Add(MaintenanceStrings.Format("Remove.Item.Drafts", Number(impact.Drafts)));
        }

        if (impact.Outbox > 0)
        {
            items.Add(impact.ScheduledOutbox > 0
                ? MaintenanceStrings.Format("Remove.Item.OutboxScheduled", Number(impact.Outbox), Number(impact.ScheduledOutbox))
                : MaintenanceStrings.Format("Remove.Item.Outbox", Number(impact.Outbox)));
        }

        if (impact.LocalSchedules > 0)
        {
            items.Add(MaintenanceStrings.Format("Remove.Item.LocalSchedules", Number(impact.LocalSchedules)));
        }

        if (impact.Rules > 0)
        {
            items.Add(MaintenanceStrings.Format("Remove.Item.Rules", Number(impact.Rules)));
        }

        if (impact.SmartTriageEnabled)
        {
            items.Add(MaintenanceStrings.Get("Remove.Item.SmartTriage"));
        }

        if (impact.AssistantAccess)
        {
            items.Add(MaintenanceStrings.Get("Remove.Item.AssistantAccess"));
        }

        if (impact.McpAccess)
        {
            items.Add(MaintenanceStrings.Get("Remove.Item.McpAccess"));
        }

        return items;
    }

    /// <summary>確認的對話框：破壞性的動作，預設按鈕是取消。</summary>
    public static ConfirmationRequest Create(AccountRemovalImpact impact)
    {
        ArgumentNullException.ThrowIfNull(impact);
        IReadOnlyList<string> items = Items(impact);
        var message = new List<string> { MaintenanceStrings.Get("Remove.Message") };
        if (impact.IsLocalArchive)
        {
            message.Add(MaintenanceStrings.Get("Remove.Message.LocalArchive"));
        }

        message.Add(items.Count > 0
            ? MaintenanceStrings.Get("Remove.Affected") + Environment.NewLine + string.Join(Environment.NewLine, items.Select(item => "• " + item))
            : MaintenanceStrings.Get("Remove.Nothing"));
        return new ConfirmationRequest(
            MaintenanceStrings.Format("Remove.Title", impact.DisplayName),
            string.Join(Environment.NewLine + Environment.NewLine, message),
            MaintenanceStrings.Get("Remove.Primary"))
        {
            IsDestructive = true,
        };
    }

    private static string Number(int value) => value.ToString("N0", CultureInfo.CurrentCulture);
}

/// <summary>
/// 移除帳號的流程：讀出影響、以確認對話框列出受影響的項目，使用者確認之後經 <see cref="IAccountRemoval"/> 移除。
/// 帳號的右鍵選單與設定中心的帳號頁都使用它，各自傳入自己視窗的確認服務。只能在介面執行緒上呼叫。
/// </summary>
public sealed class AccountRemovalFlow
{
    private readonly IAccountRemoval _removal;
    private readonly Action<Exception>? _onFailure;

    /// <param name="removal">讀取影響與移除。</param>
    /// <param name="onFailure">非預期的失敗時呼叫（記錄用）；使用者看到的是 <see cref="AccountRemovalOutcome.Failed"/> 的說明。</param>
    public AccountRemovalFlow(IAccountRemoval removal, Action<Exception>? onFailure = null)
    {
        ArgumentNullException.ThrowIfNull(removal);
        _removal = removal;
        _onFailure = onFailure;
    }

    /// <summary>
    /// 讀出影響並確認，確認之後移除。不以例外結束（取消除外）。
    /// </summary>
    /// <param name="account">要移除的帳號。</param>
    /// <param name="confirmations">呼叫端視窗的確認服務；為 <see langword="null"/> 時（視窗還沒有承載）不移除，結果是取消。</param>
    /// <param name="cancellationToken">只取消讀取影響與確認之前的步驟；確認之後的移除不能取消。</param>
    /// <returns>結果與帳號的顯示名稱（帳號不存在時是空字串）。</returns>
    public async Task<(AccountRemovalOutcome Outcome, string DisplayName)> RunAsync(AccountId account, ConfirmationService? confirmations, CancellationToken cancellationToken)
    {
        AccountRemovalImpact? impact;
        try
        {
            impact = await _removal.GetImpactAsync(account, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            _onFailure?.Invoke(exception);
            return (AccountRemovalOutcome.Failed, string.Empty);
        }

        if (impact is null)
        {
            return (AccountRemovalOutcome.NotFound, string.Empty);
        }

        if (confirmations is null)
        {
            return (AccountRemovalOutcome.Cancelled, impact.DisplayName);
        }

        ConfirmationResult answer = await confirmations.ConfirmAsync(AccountRemovalConfirmation.Create(impact));
        if (answer.Choice != ConfirmationChoice.Primary)
        {
            return (AccountRemovalOutcome.Cancelled, impact.DisplayName);
        }

        try
        {
            AccountRemovalResult result = await _removal.RemoveAsync(account);
            return (result.Removed ? AccountRemovalOutcome.Removed : AccountRemovalOutcome.NotFound, impact.DisplayName);
        }
#pragma warning disable CA1031 // 移除的非預期失敗不得讓應用程式結束；記錄並說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _onFailure?.Invoke(exception);
            return (AccountRemovalOutcome.Failed, impact.DisplayName);
        }
    }

    /// <summary>結果要以短暫通知告訴使用者的文字；取消時為 <see langword="null"/>（使用者自己取消，不必說明）。</summary>
    public static string? ResultText(AccountRemovalOutcome outcome, string displayName) => outcome switch
    {
        AccountRemovalOutcome.Removed => MaintenanceStrings.Format("Remove.Done", displayName),
        AccountRemovalOutcome.NotFound => MaintenanceStrings.Get("Remove.NotFound"),
        AccountRemovalOutcome.Failed => MaintenanceStrings.Get("Remove.Failed"),
        _ => null,
    };
}

/// <summary>
/// 「移除帳號」命令（<see cref="CommandIds.FolderRemoveAccount"/>）：作用對象是資料夾窗格的帳號節點，以主視窗的確認服務執行
/// <see cref="AccountRemovalFlow"/>，結果以短暫通知說明。作用對象不是帳號節點時說明要選擇帳號。只能在介面執行緒上使用。
/// </summary>
public sealed class AccountRemovalCommands
{
    private readonly AccountRemovalFlow _flow;
    private readonly ConfirmationService _confirmations;
    private readonly ToastService _toasts;

    public AccountRemovalCommands(AccountRemovalFlow flow, ConfirmationService confirmations, ToastService toasts)
    {
        ArgumentNullException.ThrowIfNull(flow);
        ArgumentNullException.ThrowIfNull(confirmations);
        ArgumentNullException.ThrowIfNull(toasts);
        _flow = flow;
        _confirmations = confirmations;
        _toasts = toasts;
    }

    /// <summary>最近一次執行；供呼叫端等待。</summary>
    public Task CurrentWork { get; private set; } = Task.CompletedTask;

    /// <summary>綁定 <see cref="CommandIds.FolderRemoveAccount"/>。</summary>
    public void Bind(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Bind(CommandIds.FolderRemoveAccount, target => CurrentWork = RemoveAsync(target));
    }

    /// <summary>移除作用對象的帳號；不以例外結束。</summary>
    public async Task RemoveAsync(CommandTarget? target)
    {
        if (target is not { Kind: CommandTargetKind.Folder, Items: [FolderTarget { Kind: FolderTargetKind.Account, Account: { } account }] })
        {
            _toasts.Show(new Toast(MaintenanceStrings.Get("Remove.NotAnAccount")));
            return;
        }

        (AccountRemovalOutcome outcome, string name) = await _flow.RunAsync(account, _confirmations, CancellationToken.None);
        if (AccountRemovalFlow.ResultText(outcome, name) is { } text)
        {
            _toasts.Show(new Toast(text));
        }
    }
}
