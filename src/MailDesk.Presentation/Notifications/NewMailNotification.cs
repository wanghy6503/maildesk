using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.Notifications;

/// <summary>通知上的一個按鈕。</summary>
/// <param name="Id">動作的識別字（英文、不含空白），按下時原樣回報。</param>
/// <param name="Label">按鈕上的文字（已在地化）。</param>
public sealed record NotificationAction(string Id, string Label);

/// <summary>通知動作的識別字。按通知本身是 <see cref="Open"/>。</summary>
public static class NotificationActions
{
    /// <summary>按通知本身：顯示主視窗並前往那封郵件。</summary>
    public const string Open = "open";

    /// <summary>標為已讀。</summary>
    public const string MarkRead = "markRead";

    /// <summary>封存。</summary>
    public const string Archive = "archive";
}

/// <summary>
/// 一則要顯示的新郵件通知。文字都已在地化、已套用顯示的轉換與隱私選項，呈現層只負責顯示與回報動作。
/// </summary>
/// <param name="Tag">這則通知的識別字；移除與回報動作都以它指稱，同一次執行中唯一。</param>
/// <param name="Messages">這則通知涵蓋的郵件，依到達的順序；單封通知只有一封。</param>
/// <param name="Account">單封通知所屬的帳號；合併的通知為 <see langword="null"/>。</param>
/// <param name="Inbox">單封通知的帳號的收件匣的檢視；合併的通知為 <see langword="null"/>。</param>
/// <param name="Thread">單封通知的討論串；合併的通知為 <see langword="null"/>。</param>
/// <param name="Title">第一行。</param>
/// <param name="Body">其餘的行，依序；是空的時只有第一行。</param>
/// <param name="Actions">按鈕；合併的通知沒有按鈕（按通知本身就是開啟）。</param>
/// <param name="Sound">顯示時發出預設音效；為否時無聲。</param>
public sealed record NewMailNotification(
    string Tag,
    IReadOnlyList<MessageId> Messages,
    AccountId? Account,
    MailboxView? Inbox,
    ThreadId? Thread,
    string Title,
    IReadOnlyList<string> Body,
    IReadOnlyList<NotificationAction> Actions,
    bool Sound)
{
    /// <summary>合併的通知（5 封以上）：沒有單一的帳號與討論串，按它只切到統一收件匣。</summary>
    public bool IsMerged => Thread is null;
}

/// <summary>使用者按了通知或通知上的按鈕。</summary>
public sealed class NotificationActivatedEventArgs : EventArgs
{
    /// <param name="tag">通知的識別字。</param>
    /// <param name="action">動作的識別字；按通知本身是 <see cref="NotificationActions.Open"/>。</param>
    public NotificationActivatedEventArgs(string tag, string action)
    {
        ArgumentException.ThrowIfNullOrEmpty(tag);
        ArgumentException.ThrowIfNullOrEmpty(action);
        Tag = tag;
        Action = action;
    }

    /// <summary>通知的識別字。</summary>
    public string Tag { get; }

    /// <summary>動作的識別字。</summary>
    public string Action { get; }
}

/// <summary>
/// 系統通知的呈現，由外觀層實作（Windows 的通知）。只在應用程式執行中處理動作；
/// 應用程式結束前以 <see cref="RemoveAll"/> 清掉通知中心裡 MailDesk 的通知。
/// </summary>
/// <remarks>所有成員都在介面執行緒上呼叫，<see cref="Activated"/> 也在介面執行緒上引發。</remarks>
public interface INotificationPresenter
{
    /// <summary>
    /// Windows 目前允許 MailDesk 顯示通知。使用者在系統設定中關閉、或群組原則關閉時為 <see langword="false"/>；
    /// 設定頁據此說明。無法判斷時為 <see langword="true"/>（不把不確定當成錯誤）。
    /// </summary>
    bool AreNotificationsAllowed { get; }

    /// <summary>顯示一則通知；同一個識別字已經顯示過時取代它。失敗只記錄，不擲例外。</summary>
    void Show(NewMailNotification notification);

    /// <summary>移除一則通知（包含通知中心裡的）；不存在時不做任何事。</summary>
    void Remove(string tag);

    /// <summary>移除 MailDesk 在通知中心的所有通知。</summary>
    void RemoveAll();

    /// <summary>使用者按了通知或它的按鈕。</summary>
    event EventHandler<NotificationActivatedEventArgs>? Activated;
}

/// <summary>
/// 按通知之後的導覽，由外觀層實作：顯示主視窗並前往那封郵件。只能在介面執行緒上呼叫。
/// </summary>
public interface INotificationNavigation
{
    /// <summary>
    /// 顯示主視窗、切到那個帳號的收件匣並選取討論串；<paramref name="inInbox"/> 為否
    /// （討論串已經不在收件匣）時改為開啟獨立閱讀視窗。
    /// </summary>
    /// <param name="inbox">那個帳號的收件匣的檢視。</param>
    /// <param name="thread">要選取或顯示的討論串。</param>
    /// <param name="inInbox">討論串目前還在收件匣。</param>
    /// <param name="cancellationToken">取消。</param>
    Task OpenThreadAsync(MailboxView inbox, ThreadId thread, bool inInbox, CancellationToken cancellationToken);

    /// <summary>顯示主視窗並切到統一收件匣（合併的通知）。</summary>
    Task OpenUnifiedInboxAsync(CancellationToken cancellationToken);
}
