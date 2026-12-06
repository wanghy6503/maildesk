using System.ComponentModel;
using MailDesk.Core.Conversion;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Conversion;

/// <summary>
/// 第一次的選擇：還沒有詢問過時，在有帳號之後以通知列詢問一次「要把簡體中文顯示為台灣繁體嗎？」。
/// 新的設定檔在第一次加入帳號之後詢問；已有帳號的設定檔（升級之後）在啟動時詢問。
/// </summary>
/// <remarks>
/// <para>
/// 通知的動作依序是「台灣字形與常用詞彙（建議）」與「只轉換字形」；關閉通知等於「不轉換」。
/// 通知列最多容納兩個動作，所以「不轉換」由關閉表達，說明文字中寫明。
/// </para>
/// <para>
/// 使用者回應（選擇一個動作或關閉）之後記錄為已詢問，之後不再詢問；在回應之前結束程式，下次啟動時再詢問。
/// 回應之前使用者已在設定中改了全域模式（或其他地方記錄了已詢問）時，視為已經選擇：收回通知並記錄已詢問，不改變使用者的選擇。
/// </para>
/// <para>除了建構式與 <see cref="Dispose"/>，所有成員只能在介面執行緒上使用。</para>
/// </remarks>
public sealed class ConversionFirstChoicePrompt : IDisposable
{
    /// <summary>通知的識別碼。</summary>
    public const string NotificationId = "conversion.firstChoice";

    private readonly IDisplayConversion _display;
    private readonly IMailboxDirectory _directory;
    private readonly NotificationBarService _notifications;
    private readonly SynchronizationContext _uiContext;
    private readonly Action<Exception> _onFailed;
    private PromptState _state = PromptState.Idle;

    /// <param name="display">台灣繁體顯示的設定服務。</param>
    /// <param name="directory">帳號的來源：有帳號之後才詢問。</param>
    /// <param name="notifications">通知列。</param>
    /// <param name="uiContext">介面執行緒的同步內容；帳號與設定的變更通知轉到這裡處理。</param>
    /// <param name="onFailed">保存選擇或讀取帳號失敗時的處理（記錄日誌）；不會再詢問，直到下次啟動。</param>
    public ConversionFirstChoicePrompt(
        IDisplayConversion display,
        IMailboxDirectory directory,
        NotificationBarService notifications,
        SynchronizationContext uiContext,
        Action<Exception> onFailed)
    {
        ArgumentNullException.ThrowIfNull(display);
        ArgumentNullException.ThrowIfNull(directory);
        ArgumentNullException.ThrowIfNull(notifications);
        ArgumentNullException.ThrowIfNull(uiContext);
        ArgumentNullException.ThrowIfNull(onFailed);
        _display = display;
        _directory = directory;
        _notifications = notifications;
        _uiContext = uiContext;
        _onFailed = onFailed;
    }

    private enum PromptState
    {
        /// <summary>還沒有開始觀察。</summary>
        Idle,

        /// <summary>還沒有帳號，等第一個帳號加入。</summary>
        Waiting,

        /// <summary>通知顯示中，等使用者回應。</summary>
        Asking,

        /// <summary>已經詢問過或已經結束，不再做任何事。</summary>
        Done,
    }

    /// <summary>通知正在等待使用者回應。</summary>
    public bool IsAsking => _state == PromptState.Asking;

    /// <summary>
    /// 開始觀察。已經詢問過時不做任何事；否則有帳號時立即詢問，沒有帳號時等到第一個帳號加入。只呼叫一次。
    /// </summary>
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (_state != PromptState.Idle)
        {
            throw new InvalidOperationException("The prompt has already been started.");
        }

        if (_display.Current.FirstChoiceAsked)
        {
            _state = PromptState.Done;
            return;
        }

        _state = PromptState.Waiting;
        _directory.Changed += OnDirectoryChanged;
        _display.Changed += OnDisplayChanged;
        _notifications.PropertyChanged += OnNotificationsChanged;
        await CheckAccountsAsync(cancellationToken);
    }

    public void Dispose()
    {
        if (_state == PromptState.Done)
        {
            return;
        }

        _state = PromptState.Done;
        Unsubscribe();
    }

    private async Task CheckAccountsAsync(CancellationToken cancellationToken)
    {
        if (_state != PromptState.Waiting)
        {
            return;
        }

        MailboxDirectory directory = await _directory.GetAsync(cancellationToken);
        if (_state == PromptState.Waiting && directory.Accounts.Count > 0)
        {
            Ask();
        }
    }

    private void Ask()
    {
        _state = PromptState.Asking;
        _notifications.Publish(new Notification(
            NotificationId,
            NotificationSeverity.Info,
            ChineseDisplayStrings.Get("FirstChoice.Title"),
            ChineseDisplayStrings.Get("FirstChoice.Message"))
        {
            Actions =
            [
                new FeedbackAction(ChineseDisplayStrings.Get("FirstChoice.Phrases"), () => Answer(ChineseConversionMode.TaiwanPhrases), _onFailed),
                new FeedbackAction(ChineseDisplayStrings.Get("FirstChoice.Characters"), () => Answer(ChineseConversionMode.TaiwanCharacters), _onFailed),
            ],
        });
    }

    /// <summary>結束詢問：收回通知、保存選擇（有的話）並記錄已詢問。保存失敗時例外交給呼叫端。</summary>
    /// <param name="mode">選擇的全域模式；使用者已在其他地方選擇時為 <see langword="null"/>，不改變目前的設定。</param>
    private Task Answer(ChineseConversionMode? mode)
    {
        if (_state is PromptState.Idle or PromptState.Done)
        {
            return Task.CompletedTask;
        }

        // 先改變狀態再收回通知：收回造成的清單變更不會被當成使用者關閉
        _state = PromptState.Done;
        Unsubscribe();
        _notifications.Remove(NotificationId);
        if (mode is { } chosen)
        {
            _display.SetGlobalMode(chosen);
        }

        _display.SetFirstChoiceAsked(true);
        return Task.CompletedTask;
    }

    private void Unsubscribe()
    {
        _directory.Changed -= OnDirectoryChanged;
        _display.Changed -= OnDisplayChanged;
        _notifications.PropertyChanged -= OnNotificationsChanged;
    }

    /// <summary>通知不在通知列上了，而這裡沒有收回它：使用者關閉了通知，等於不轉換。</summary>
    private void OnNotificationsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_state == PromptState.Asking
            && e.PropertyName == nameof(NotificationBarService.Items)
            && !_notifications.Items.Any(notification => notification.Id == NotificationId))
        {
            Run(() => Answer(ChineseConversionMode.Off));
        }
    }

    private void OnDirectoryChanged(object? sender, EventArgs e) =>
        _uiContext.Post(_ => Run(() => CheckAccountsAsync(CancellationToken.None)), null);

    /// <summary>全域模式或已詢問在其他地方改變（例如設定頁）：使用者已經做了選擇，不再詢問。</summary>
    private void OnDisplayChanged(object? sender, DisplayConversionChangedEventArgs e)
    {
        if ((e.Changes & (DisplayConversionChanges.GlobalMode | DisplayConversionChanges.FirstChoice)) != 0)
        {
            _uiContext.Post(_ => Run(() => Answer(null)), null);
        }
    }

    private async void Run(Func<Task> work)
    {
#pragma warning disable CA1031 // 失敗交給發布者記錄；介面的事件處理常式不得讓例外中止程式
        try
        {
            await work();
        }
        catch (Exception exception)
        {
            _onFailed(exception);
        }
#pragma warning restore CA1031
    }
}
