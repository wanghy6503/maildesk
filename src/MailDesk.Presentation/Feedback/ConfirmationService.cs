using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Feedback;

/// <summary>
/// 確認對話框。同一時間只顯示一個，後來的請求依序排隊，前一個關閉後才顯示下一個。只能在介面執行緒上呼叫。
/// </summary>
public sealed class ConfirmationService
{
    private readonly IConfirmationPresenter _presenter;
    private readonly StringTable _text = StringTable.For<FeedbackStrings>();
    private Task _tail = Task.CompletedTask;

    public ConfirmationService(IConfirmationPresenter presenter)
    {
        ArgumentNullException.ThrowIfNull(presenter);
        _presenter = presenter;
    }

    /// <summary>
    /// 排入一個確認請求，完成時回傳使用者的選擇。破壞性的確認以取消為預設按鈕，其餘以主要動作為預設按鈕。
    /// </summary>
    public Task<ConfirmationResult> ConfirmAsync(ConfirmationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Title);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.PrimaryText);

        var dialog = new ConfirmationDialog(
            request.Title,
            request.Message,
            request.PrimaryText,
            request.IsDestructive,
            request.CancelText ?? _text["ConfirmationCancel"],
            request.SecondaryText,
            request.DontAskAgainText,
            request.IsDestructive ? ConfirmationChoice.Cancel : ConfirmationChoice.Primary);

        Task<ConfirmationResult> result = ShowAfterAsync(_tail, dialog);
        _tail = result;
        return result;
    }

    private async Task<ConfirmationResult> ShowAfterAsync(Task previous, ConfirmationDialog dialog)
    {
        // 前一個對話框不論結果如何（包含顯示失敗）都不影響後面的請求；續接在介面執行緒上
        await previous.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);

        ConfirmationResult result;
        try
        {
            result = await _presenter.ShowAsync(dialog);
        }
        catch (OperationCanceledException)
        {
            return ConfirmationResult.Cancelled;
        }

        return result.Choice == ConfirmationChoice.Cancel ? ConfirmationResult.Cancelled : result;
    }
}
