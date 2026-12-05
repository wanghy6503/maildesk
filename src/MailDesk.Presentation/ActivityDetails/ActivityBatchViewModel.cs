using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Operations;

namespace MailDesk.Presentation.ActivityDetails;

/// <summary>
/// 活動明細中的一列：一個批次在一個帳號裡還沒送出或失敗的變更，以及它提供的動作。
/// </summary>
/// <remarks>
/// 內容在建立後不變；日誌改變時由 <see cref="ActivityViewModel"/> 換成新的列。
/// 重試在不能重試時仍然可以用鍵盤到達：介面以 <see cref="RetryUnavailableReason"/> 顯示為不可用，
/// 使用者仍然啟動它時說明原因，不送出任何變更。
/// </remarks>
public sealed class ActivityBatchViewModel
{
    internal ActivityBatchViewModel(ActivityViewModel owner, ActivityBatch batch, TimeZoneInfo zone)
    {
        Source = batch;
        Description = ActivityText.Batch(batch);
        StateText = ActivityText.State(batch.State);
        CreatedText = ActivityText.Created(batch.CreatedAt, zone);
        ReasonText = ActivityText.Reason(batch.LastError);
        RetryUnavailableReason = IsFailed && !batch.CanRetry ? ActivityText.RetryUnavailable : null;
        RetryCommand = new AsyncRelayCommand(() => owner.RetryAsync(batch));
        AbandonCommand = new AsyncRelayCommand(() => owner.AbandonAsync(batch.Batch));
        ShowMessagesCommand = new AsyncRelayCommand(() => owner.ShowMessagesAsync(batch));
        AutomationName = ActivityText.Join([Description, StateText, ReasonText, CreatedText]);
    }

    /// <summary>讀到的那一列。</summary>
    public ActivityBatch Source { get; }

    /// <summary>批次；重試與放棄作用在整個批次（所有帳號）。</summary>
    public long Batch => Source.Batch;

    public AccountId Account => Source.Account;

    /// <summary>這個帳號中受影響的討論串；「顯示郵件」選取它們。</summary>
    public IReadOnlyList<ThreadId> Threads => Source.Threads;

    /// <summary>需要使用者處理：提供重試與放棄。</summary>
    public bool IsFailed => Source.State == ActivityBatchState.Failed;

    /// <summary>有受影響的討論串可以顯示。</summary>
    public bool CanShowMessages => Source.Threads.Count > 0;

    /// <summary>重試不可用的原因；可用或不是失敗的列時為 <see langword="null"/>。</summary>
    public string? RetryUnavailableReason { get; }

    /// <summary>動作與討論串數，例如「封存：3 個討論串」。</summary>
    public string Description { get; }

    /// <summary>等待送出或失敗。</summary>
    public string StateText { get; }

    /// <summary>建立的時間。</summary>
    public string CreatedText { get; }

    /// <summary>最後一次的錯誤；沒有時為 <see langword="null"/>。</summary>
    public string? ReasonText { get; }

    /// <summary>輔助技術讀出的完整名稱：動作、狀態、原因與建立的時間。</summary>
    public string AutomationName { get; }

    public string RetryLabel { get; } = ActivityText.Retry;

    public string AbandonLabel { get; } = ActivityText.Abandon;

    public string ShowMessagesLabel { get; } = ActivityText.ShowMessages;

    /// <summary>重試；不能重試時只說明原因（<see cref="ActivityViewModel.ShowUnavailableReason"/>）。</summary>
    public IAsyncRelayCommand RetryCommand { get; }

    /// <summary>放棄：取消失敗的操作，介面回到已確認狀態。</summary>
    public IAsyncRelayCommand AbandonCommand { get; }

    /// <summary>顯示受影響的郵件：關閉活動明細，切到帳號的所有郵件並選取它們。</summary>
    public IAsyncRelayCommand ShowMessagesCommand { get; }
}

/// <summary>活動明細中一個帳號的一組列。</summary>
/// <param name="Account">帳號。</param>
/// <param name="Name">帳號的名稱；帳號目錄中已經沒有這個帳號時為 <see langword="null"/>。</param>
/// <param name="Items">這個帳號的列，依批次建立的順序。</param>
public sealed record ActivityAccountGroup(AccountId Account, string? Name, IReadOnlyList<ActivityBatchViewModel> Items);
